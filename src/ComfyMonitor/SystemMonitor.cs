using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>CPU 使用率（取れなければ null）と、物理メモリの使用量。</summary>
internal readonly record struct SystemSnapshot(double? CpuPercent, ulong MemUsed, ulong MemTotal)
{
    public double MemPercent => MemTotal == 0 ? 0 : MemUsed * 100.0 / MemTotal;
}

/// <summary>GetSystemTimes が返す累計時間（100ns 単位）。kernel には idle も含まれる。</summary>
internal readonly record struct CpuTimes(ulong Idle, ulong Kernel, ulong User);

/// <summary>
/// CPU 使用率は GetSystemTimes の前回との差から、メモリは GlobalMemoryStatusEx から取る。
/// どちらも一瞬で終わる同期呼び出しなので、UI スレッドで呼んでよい。
/// </summary>
internal sealed class SystemMonitor
{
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

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref mem)
            ? new SystemSnapshot(_lastCpu, mem.TotalPhys - mem.AvailPhys, mem.TotalPhys)
            : new SystemSnapshot(_lastCpu, 0, 0);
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
