using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>物理ディスク 1 台分。Key は PDH のインスタンス名（例「0 C:」）で、表示する項目の保存に使う。</summary>
internal readonly record struct DiskSample(string Key, string Label, double ActivePercent, double ReadBps, double WriteBps);

/// <summary>監視しているネットワークアダプタ 1 つ分。BandwidthBps はリンク速度（ビット毎秒、取れなければ null）。</summary>
internal readonly record struct NetSample(string Name, double RxBps, double TxBps, double? BandwidthBps)
{
    /// <summary>バーの長さ（0〜1）。全二重なので、送信と受信の多いほうをリンク速度で割る。</summary>
    public double Fraction => IoMonitor.NetFraction(RxBps, TxBps, BandwidthBps);
}

internal sealed record IoSnapshot(IReadOnlyList<DiskSample> Disks, NetSample? Net)
{
    public static readonly IoSnapshot Empty = new([], null);
}

/// <summary>
/// ディスク（物理ディスクごと）と通信量を、パフォーマンスカウンタ（PDH）で取る。
/// ディスクのバーはタスクマネージャーの「アクティブな時間」と同じく 100 − % Idle Time。
/// 通信量は既定の通信経路（インターネットへの経路）のアダプタを自動で選ぶ。settings.json の NetworkAdapter で固定もできる。
/// どれも一瞬で終わる同期呼び出しなので、UI スレッドで呼んでよい。
/// </summary>
internal sealed class IoMonitor : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

    private IntPtr _query;
    private IntPtr _diskIdle, _diskRead, _diskWrite;
    private IntPtr _netRx, _netTx, _netBandwidth;

    private string _adapterSetting;
    private string? _adapterInstance; // PDH のインスタンス名
    private string? _adapterName;     // 表示用（「Wi-Fi」など、接続の名前）
    private readonly System.Diagnostics.Stopwatch _sinceResolve = new();
    private static readonly TimeSpan ResolveEvery = TimeSpan.FromSeconds(10); // Wi-Fi と有線の切り替えなどに追従する

    public IoMonitor(string? adapterSetting)
    {
        _adapterSetting = adapterSetting?.Trim() ?? "";
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0)
            {
                return;
            }

            _query = q;
            // 1 つでも追加できなければ、その項目は出さない（値が取れないだけで、アプリは動き続ける）
            Add(@"\PhysicalDisk(*)\% Idle Time", out _diskIdle);
            Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec", out _diskRead);
            Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec", out _diskWrite);
            Add(@"\Network Interface(*)\Bytes Received/sec", out _netRx);
            Add(@"\Network Interface(*)\Bytes Sent/sec", out _netTx);
            Add(@"\Network Interface(*)\Current Bandwidth", out _netBandwidth);
            PdhCollectQueryData(q); // 毎秒の値は 2 回の差で決まるので、1 回目を取っておく
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _query = IntPtr.Zero;
        }
    }

    private void Add(string path, out IntPtr counter)
    {
        if (PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out counter) != 0)
        {
            counter = IntPtr.Zero;
        }
    }

    /// <summary>settings.json の NetworkAdapter が変わったとき。空なら自動で選ぶ。</summary>
    public void SetAdapter(string? adapterSetting)
    {
        string next = adapterSetting?.Trim() ?? "";
        if (next != _adapterSetting)
        {
            _adapterSetting = next;
            _sinceResolve.Reset(); // 次の Read で選び直す
        }
    }

    public IoSnapshot Read()
    {
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0)
        {
            return IoSnapshot.Empty;
        }

        return new IoSnapshot(ReadDisks(), ReadNet());
    }

    private List<DiskSample> ReadDisks()
    {
        var idle = ReadArray(_diskIdle);
        var read = ReadArray(_diskRead);
        var write = ReadArray(_diskWrite);
        var disks = new List<DiskSample>(idle.Count);
        foreach (var (key, idlePercent) in idle)
        {
            if (key == "_Total")
            {
                continue;
            }

            disks.Add(new DiskSample(key, DiskLabel(key), DiskActivePercent(idlePercent),
                read.GetValueOrDefault(key), write.GetValueOrDefault(key)));
        }

        disks.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return disks;
    }

    private NetSample? ReadNet()
    {
        if (!_sinceResolve.IsRunning || _sinceResolve.Elapsed >= ResolveEvery)
        {
            (_adapterInstance, _adapterName) = ResolveAdapter(_adapterSetting);
            _sinceResolve.Restart();
        }

        if (_adapterInstance is not string instance)
        {
            return null;
        }

        var rx = ReadArray(_netRx);
        if (!rx.TryGetValue(instance, out double rxBps))
        {
            return null; // アダプタが外された・無効になった（次に選び直すまで出さない）
        }

        double txBps = ReadArray(_netTx).GetValueOrDefault(instance);
        double? bw = ReadArray(_netBandwidth).TryGetValue(instance, out double b) && b > 0 ? b : null;
        return new NetSample(_adapterName ?? instance, rxBps, txBps, bw);
    }

    /// <summary>
    /// 監視するアダプタを決める。設定が空なら、インターネットへの経路に使われるアダプタ（GetBestInterface：
    /// 経路表を引くだけで、通信はしない）。設定があれば、接続の名前（「Wi-Fi」など）か説明（製品名）で探す。
    /// </summary>
    private static (string? Instance, string? Name) ResolveAdapter(string setting)
    {
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces();
            NetworkInterface? nic;
            if (setting.Length > 0)
            {
                nic = nics.FirstOrDefault(n => string.Equals(n.Name, setting, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(n.Description, setting, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(PdhInstanceName(n.Description), setting, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                uint dest = BitConverter.ToUInt32([8, 8, 8, 8], 0); // ネットワークバイト順の 8.8.8.8
                nic = GetBestInterface(dest, out uint index) == 0
                    ? nics.FirstOrDefault(n => SafeIpv4Index(n) == (int)index)
                    : null;
            }

            return nic is null ? (null, null) : (PdhInstanceName(nic.Description), nic.Name);
        }
        catch (Exception ex) when (ex is NetworkInformationException or DllNotFoundException or EntryPointNotFoundException)
        {
            return (null, null);
        }
    }

    private static int SafeIpv4Index(NetworkInterface n)
    {
        try
        {
            return n.GetIPProperties().GetIPv4Properties()?.Index ?? -1;
        }
        catch (NetworkInformationException)
        {
            return -1;
        }
    }

    /// <summary>ワイルドカードのカウンタを読み、インスタンス名 → 値にする。読めなければ空。</summary>
    private static Dictionary<string, double> ReadArray(IntPtr counter)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (counter == IntPtr.Zero)
        {
            return result;
        }

        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, out _, IntPtr.Zero) != PdhMoreData || size == 0)
        {
            return result;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, out uint count, buffer) != 0)
            {
                return result;
            }

            // PDH_FMT_COUNTERVALUE_ITEM_W：名前へのポインタ + PDH_FMT_COUNTERVALUE（8 バイト境界）
            int itemSize = IntPtr.Size + Marshal.SizeOf<PdhFmtCounterValue>();
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * itemSize;
                string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                var value = Marshal.PtrToStructure<PdhFmtCounterValue>(item + IntPtr.Size);
                if (name is not null && value.CStatus == 0 && double.IsFinite(value.DoubleValue))
                {
                    result[name] = value.DoubleValue; // 同じ名前のアダプタが複数あれば後のもの
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    // ---- 純粋ロジック ----

    /// <summary>アクティブな時間（%）。% Idle Time は 100 を超えることがあるので 0〜100 に収める。</summary>
    internal static double DiskActivePercent(double idlePercent) =>
        double.IsFinite(idlePercent) ? Math.Clamp(100 - idlePercent, 0, 100) : 0;

    /// <summary>PDH のインスタンス名（「0 C: D:」）から表示名を作る。ドライブ文字が無ければ「Disk0」。</summary>
    internal static string DiskLabel(string instance)
    {
        var parts = instance.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var letters = parts.Skip(1).ToArray();
        return letters.Length > 0 ? string.Join("", letters) : $"Disk{(parts.Length > 0 ? parts[0] : "?")}";
    }

    /// <summary>
    /// アダプタの説明（製品名）を、PDH の Network Interface のインスタンス名に直す。
    /// PDH は「(」「)」を「[」「]」に、「#」「/」「\」を「_」に置き換える。
    /// </summary>
    internal static string PdhInstanceName(string description) => description
        .Replace('(', '[').Replace(')', ']').Replace('#', '_').Replace('/', '_').Replace('\\', '_');

    /// <summary>通信量のバーの長さ（0〜1）。送信と受信の多いほう（バイト毎秒）× 8 ÷ リンク速度。速度が分からなければ 0。</summary>
    internal static double NetFraction(double rxBps, double txBps, double? bandwidthBitsPerSec) =>
        bandwidthBitsPerSec is double bw && bw > 0 ? Math.Clamp(Math.Max(rxBps, txBps) * 8 / bw, 0, 1) : 0;
}
