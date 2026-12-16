using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiteGlass.Providers;

public readonly record struct TelemetrySnapshot(
    float CpuPercent,
    float RamPercent,
    ulong RamUsedBytes,
    ulong RamTotalBytes,
    double NetRxBytesPerSec,
    double NetTxBytesPerSec);

/// <summary>
/// Polls CPU (PDH with GetSystemTimes fallback), Memory (GlobalMemoryStatusEx),
/// and Network throughput (GetIfTable2) with zero per-tick managed allocations.
/// </summary>
public sealed partial class HardwareTelemetry : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint IF_TYPE_SOFTWARE_LOOPBACK = 24;
    private const uint IF_TYPE_TUNNEL = 131;
    private const int IF_OPER_STATUS_UP = 1;
    private const int MEDIA_CONNECT_STATE_CONNECTED = 1;

    private nint _pdhQuery;
    private nint _pdhCpuCounter;
    private bool _pdhReady;

    private ulong _prevIdleTime;
    private ulong _prevKernelTime;
    private ulong _prevUserTime;
    private bool _hasPrevSysTimes;

    private ulong _prevNetRx;
    private ulong _prevNetTx;
    private long _prevNetTimestamp;
    private bool _hasPrevNet;

    public TelemetrySnapshot Current { get; private set; }

    public HardwareTelemetry()
    {
        TryInitPdh();
        Poll();
    }

    private void TryInitPdh()
    {
        if (PdhOpenQueryW(null, 0, out _pdhQuery) != 0)
        {
            return;
        }

        if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\% Processor Utility", 0, out _pdhCpuCounter) == 0 ||
            PdhAddEnglishCounterW(_pdhQuery, @"\Processor(_Total)\% Processor Time", 0, out _pdhCpuCounter) == 0)
        {
            PdhCollectQueryData(_pdhQuery);
            _pdhReady = true;
        }
        else
        {
            PdhCloseQuery(_pdhQuery);
            _pdhQuery = 0;
        }
    }

    public TelemetrySnapshot Poll()
    {
        float cpu = ReadCpuPercent();
        (float ramPct, ulong ramUsed, ulong ramTotal) = ReadMemory();
        (double rxSec, double txSec) = ReadNetwork();

        Current = new TelemetrySnapshot(cpu, ramPct, ramUsed, ramTotal, rxSec, txSec);
        return Current;
    }

    private float ReadCpuPercent()
    {
        if (_pdhReady && _pdhQuery != 0 && _pdhCpuCounter != 0)
        {
            if (PdhCollectQueryData(_pdhQuery) == 0 &&
                PdhGetFormattedCounterValue(_pdhCpuCounter, PDH_FMT_DOUBLE, out _, out PDH_FMT_COUNTERVALUE value) == 0 &&
                value.CStatus == 0)
            {
                return Math.Clamp((float)value.DoubleValue, 0f, 100f);
            }
        }

        if (!GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
        {
            return Current.CpuPercent;
        }

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasPrevSysTimes)
        {
            _prevIdleTime = idle;
            _prevKernelTime = kernel;
            _prevUserTime = user;
            _hasPrevSysTimes = true;
            return 0f;
        }

        ulong deltaIdle = idle - _prevIdleTime;
        ulong deltaKernel = kernel - _prevKernelTime;
        ulong deltaUser = user - _prevUserTime;

        _prevIdleTime = idle;
        _prevKernelTime = kernel;
        _prevUserTime = user;

        ulong total = deltaKernel + deltaUser;
        if (total == 0)
        {
            return 0f;
        }

        double busy = (double)(total - deltaIdle) / total * 100.0;
        return Math.Clamp((float)busy, 0f, 100f);
    }

    private static (float Percent, ulong UsedBytes, ulong TotalBytes) ReadMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return (0f, 0, 0);
        }

        ulong used = mem.ullTotalPhys - mem.ullAvailPhys;
        float pct = (float)((double)used / mem.ullTotalPhys * 100.0);
        return (Math.Clamp(pct, 0f, 100f), used, mem.ullTotalPhys);
    }

    private unsafe (double RxBytesPerSec, double TxBytesPerSec) ReadNetwork()
    {
        if (GetIfTable2(out nint tablePtr) != 0 || tablePtr == 0)
        {
            return (0, 0);
        }

        ulong totalRx = 0;
        ulong totalTx = 0;

        try
        {
            uint numEntries = *(uint*)tablePtr;
            byte* rowBase = (byte*)tablePtr + 8; // 4-byte NumEntries + 4-byte alignment padding
            const int rowStride = 1352;

            for (uint i = 0; i < numEntries; i++)
            {
                MIB_IF_ROW2* row = (MIB_IF_ROW2*)(rowBase + i * rowStride);
                if (row->Type == IF_TYPE_SOFTWARE_LOOPBACK || row->Type == IF_TYPE_TUNNEL)
                {
                    continue;
                }

                // Skip filter interfaces (bit 1) to avoid double counting physical NIC traffic.
                if ((row->Flags & 0x02) != 0)
                {
                    continue;
                }

                if (row->OperStatus != IF_OPER_STATUS_UP || row->MediaConnectState != MEDIA_CONNECT_STATE_CONNECTED)
                {
                    continue;
                }

                totalRx += row->InOctets;
                totalTx += row->OutOctets;
            }
        }
        finally
        {
            FreeMibTable(tablePtr);
        }

        long now = Stopwatch.GetTimestamp();
        if (!_hasPrevNet)
        {
            _prevNetRx = totalRx;
            _prevNetTx = totalTx;
            _prevNetTimestamp = now;
            _hasPrevNet = true;
            return (0, 0);
        }

        double elapsed = (double)(now - _prevNetTimestamp) / Stopwatch.Frequency;
        if (elapsed <= 0.05)
        {
            return (Current.NetRxBytesPerSec, Current.NetTxBytesPerSec);
        }

        double rxRate = totalRx >= _prevNetRx ? (totalRx - _prevNetRx) / elapsed : 0;
        double txRate = totalTx >= _prevNetTx ? (totalTx - _prevNetTx) / elapsed : 0;

        _prevNetRx = totalRx;
        _prevNetTx = totalTx;
        _prevNetTimestamp = now;

        return (rxRate, txRate);
    }

    public void Dispose()
    {
        if (_pdhQuery != 0)
        {
            PdhCloseQuery(_pdhQuery);
            _pdhQuery = 0;
            _pdhCpuCounter = 0;
            _pdhReady = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public int Padding;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private struct MIB_IF_ROW2
    {
        [FieldOffset(1128)] public uint Type;
        [FieldOffset(1152)] public byte Flags;
        [FieldOffset(1156)] public int OperStatus;
        [FieldOffset(1164)] public int MediaConnectState;
        [FieldOffset(1208)] public ulong InOctets;
        [FieldOffset(1280)] public ulong OutOctets;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(out nint table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(nint memory);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PdhOpenQueryW(string? szDataSource, nuint dwUserData, out nint phQuery);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nuint dwUserData, out nint phCounter);

    [LibraryImport("pdh.dll")]
    private static partial int PdhCollectQueryData(nint hQuery);

    [LibraryImport("pdh.dll")]
    private static partial int PdhGetFormattedCounterValue(nint hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);

    [LibraryImport("pdh.dll")]
    private static partial int PdhCloseQuery(nint hQuery);
}
