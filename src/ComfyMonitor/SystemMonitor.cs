using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>CPU 使用率と実効クロック（GHz）（取れなければ null）と、物理メモリの使用量。</summary>
internal readonly record struct SystemSnapshot(double? CpuPercent, ulong MemUsed, ulong MemTotal, double? CpuGhz = null)
{
    public double MemPercent => MemTotal == 0 ? 0 : MemUsed * 100.0 / MemTotal;
}

/// <summary>GetSystemTimes が返す累計時間（100ns 単位）。kernel には idle も含まれる。</summary>
internal readonly record struct CpuTimes(ulong Idle, ulong Kernel, ulong User);

/// <summary>
/// CPU 使用率は GetSystemTimes の前回との差から、メモリは GlobalMemoryStatusEx から、
/// 実効クロックはパフォーマンスカウンタ（PDH）の「基本クロック × % Processor Performance」から取る。
/// どれも一瞬で終わる同期呼び出しなので、UI スレッドで呼んでよい。
/// </summary>
internal sealed class SystemMonitor : IDisposable
{
    // ---- PDH（Performance Data Helper）----
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000; // ターボ中は 100% を超えるので、100 で頭打ちにしない
    private const string FrequencyPath = @"\Processor Information(_Total)\Processor Frequency";
    private const string PerformancePath = @"\Processor Information(_Total)\% Processor Performance";

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue; // 共用体は 8 バイト境界に置かれる
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    // 英語名で指定する（PdhAddCounter だと、日本語の Windows ではカウンタ名も日本語でないと通らない）
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    private IntPtr _pdhQuery;
    private IntPtr _freqCounter;
    private IntPtr _perfCounter;
    private double? _lastGhz;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    private const ulong MinSampleTicks = 1_000_000; // 100ns 単位で 100ms

    private CpuTimes? _prev;
    private double? _lastCpu;

    public SystemMonitor()
    {
        _prev = ReadCpuTimes(); // 最初の Read で差を取れるように、ここで 1 回取っておく
        OpenClockQuery();
    }

    private void OpenClockQuery()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0)
            {
                return;
            }

            if (PdhAddEnglishCounterW(q, FrequencyPath, IntPtr.Zero, out _freqCounter) != 0
                || PdhAddEnglishCounterW(q, PerformancePath, IntPtr.Zero, out _perfCounter) != 0)
            {
                PdhCloseQuery(q);
                return;
            }

            _pdhQuery = q;
            PdhCollectQueryData(q); // % Processor Performance は 2 回の差で決まるので、1 回目を取っておく
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _pdhQuery = IntPtr.Zero;
        }
    }

    /// <summary>取れなかったときは前回の値を返す（間隔が短すぎると PDH が値を返さないことがある）。</summary>
    private double? ReadClockGhz()
    {
        if (_pdhQuery == IntPtr.Zero || PdhCollectQueryData(_pdhQuery) != 0)
        {
            return _lastGhz;
        }

        if (PdhGetFormattedCounterValue(_freqCounter, PdhFmtDouble, out _, out var freq) == 0 && freq.CStatus == 0
            && PdhGetFormattedCounterValue(_perfCounter, PdhFmtDouble | PdhFmtNoCap100, out _, out var perf) == 0 && perf.CStatus == 0
            && EffectiveGhz(freq.DoubleValue, perf.DoubleValue) is double ghz)
        {
            _lastGhz = ghz;
        }

        return _lastGhz;
    }

    /// <summary>
    /// 実効クロック（GHz）。基本クロック（MHz）× % Processor Performance。タスクマネージャーの「速度」と同じ考え方。
    /// 基本クロックだけ（WMI の CurrentClockSpeed など）では、ターボや省電力で変わる分が出ない。
    /// </summary>
    internal static double? EffectiveGhz(double baseMhz, double performancePercent) =>
        double.IsFinite(baseMhz) && double.IsFinite(performancePercent) && baseMhz > 0 && performancePercent > 0
            ? baseMhz * performancePercent / 100.0 / 1000.0
            : null;

    public void Dispose()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            PdhCloseQuery(_pdhQuery);
            _pdhQuery = IntPtr.Zero;
        }
    }

    /// <summary>取れなかった値は、CPU なら null、メモリなら MemTotal = 0 で返す。</summary>
    public SystemSnapshot Read()
    {
        if (ReadCpuTimes() is CpuTimes now)
        {
            if (_prev is CpuTimes p && CpuPercent(p, now) is double cpu)
            {
                _lastCpu = cpu;
            }

            // 時間が進んでいない（設定の反映などで続けて呼ばれた）ときは null なので、前回の値をそのまま出す
            _prev = now;
        }

        double? ghz = ReadClockGhz();
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref mem)
            ? new SystemSnapshot(_lastCpu, mem.TotalPhys - mem.AvailPhys, mem.TotalPhys, ghz)
            : new SystemSnapshot(_lastCpu, 0, 0, ghz);
    }

    private static CpuTimes? ReadCpuTimes() =>
        GetSystemTimes(out var idle, out var kernel, out var user)
            ? new CpuTimes(idle.Value, kernel.Value, user.Value)
            : null;

    /// <summary>
    /// 2 回の累計時間の差から CPU 使用率（0〜100）を出す。kernel には idle が含まれるので、
    /// 使用率 = 1 - idle の差 / (kernel の差 + user の差)。差が小さすぎる（続けて呼んだ）ときや逆行のときは null。
    /// </summary>
    /// <remarks>
    /// 累計時間は約 15.6ms 刻みでしか進まないので、間隔が短いと 0% や 100% に振れる。
    /// 全コア合計で 100ms 分（8 コアなら実時間で約 12ms）に満たない差は使わない。
    /// </remarks>
    internal static double? CpuPercent(CpuTimes prev, CpuTimes cur)
    {
        if (cur.Idle < prev.Idle || cur.Kernel < prev.Kernel || cur.User < prev.User)
        {
            return null;
        }

        ulong idle = cur.Idle - prev.Idle;
        ulong total = cur.Kernel - prev.Kernel + (cur.User - prev.User);
        if (total < MinSampleTicks)
        {
            return null;
        }

        return Math.Clamp((1.0 - (double)idle / total) * 100.0, 0, 100);
    }
}
