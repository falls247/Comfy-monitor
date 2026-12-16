using System.Runtime.InteropServices;

namespace ComfyMonitor;

internal readonly record struct GpuSnapshot(uint UtilPercent, ulong MemUsed, ulong MemTotal, uint TempC)
{
    public double MemPercent => MemTotal == 0 ? 0 : MemUsed * 100.0 / MemTotal;
}

/// <summary>
/// NVML（NVIDIA Management Library, nvml.dll）を P/Invoke で直接呼ぶ。
/// nvml.dll はドライバと一緒に System32 に入る。無い・失敗時は Read() が null を返す。
/// </summary>
internal sealed class NvmlGpuMonitor : IDisposable
{
    private const string Dll = "nvml.dll";
    private const int NvmlSuccess = 0;
    private const int NvmlTemperatureGpu = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    // nvidia-smi と同じ「予約領域を除いた使用量」を返す v2 構造体
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemoryV2
    {
        public uint Version;
        public ulong Total;
        public ulong Reserved;
        public ulong Free;
        public ulong Used;
    }

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetMemoryInfo_v2")]
    private static extern int GetMemoryInfoV2(IntPtr device, ref NvmlMemoryV2 mem);

    [DllImport(Dll, EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport(Dll, EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int GetHandleByIndex(uint index, out IntPtr device);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    private static extern int GetUtilizationRates(IntPtr device, out NvmlUtilization util);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetMemoryInfo")]
    private static extern int GetMemoryInfo(IntPtr device, out NvmlMemory mem);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetTemperature")]
    private static extern int GetTemperature(IntPtr device, int sensor, out uint temp);

    private readonly IntPtr _device;
    private readonly bool _initialized;

    public bool Available => _initialized && _device != IntPtr.Zero;

    public NvmlGpuMonitor(int gpuIndex)
    {
        try
        {
            if (NvmlInit() != NvmlSuccess)
            {
                return;
            }

            _initialized = true;
            if (GetHandleByIndex((uint)Math.Max(gpuIndex, 0), out var dev) == NvmlSuccess)
            {
                _device = dev;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _initialized = false;
        }
    }

    public GpuSnapshot? Read()
    {
        if (!Available)
        {
            return null;
        }

        try
        {
            if (GetUtilizationRates(_device, out var u) != NvmlSuccess
                || !TryGetMemory(out ulong used, out ulong total)
                || GetTemperature(_device, NvmlTemperatureGpu, out uint t) != NvmlSuccess)
            {
                return null;
            }

            return new GpuSnapshot(u.Gpu, used, total, t);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private bool _v2Unsupported;

    private bool TryGetMemory(out ulong used, out ulong total)
    {
        if (!_v2Unsupported)
        {
            try
            {
                var v2 = new NvmlMemoryV2 { Version = (uint)Marshal.SizeOf<NvmlMemoryV2>() | (2u << 24) };
                if (GetMemoryInfoV2(_device, ref v2) == NvmlSuccess)
                {
                    used = v2.Used;
                    total = v2.Total;
                    return true;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // 古いドライバ
            }

            _v2Unsupported = true;
        }

        if (GetMemoryInfo(_device, out var m) == NvmlSuccess)
        {
            used = m.Used;
            total = m.Total;
            return true;
        }

        used = total = 0;
        return false;
    }

    public void Dispose()
    {
        if (_initialized)
        {
            try { NvmlShutdown(); } catch (Exception) { /* 終了時は無視 */ }
        }
    }
}
