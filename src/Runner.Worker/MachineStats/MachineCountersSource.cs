using System;
using System.Buffers.Text;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace GitHub.Runner.Worker.MachineStats
{
    // Reads one host-wide snapshot. Implementations never throw from TryRead.
    public abstract class MachineCountersSource
    {
        public abstract bool TryRead(out MachineCounters counters);

        // Null on an OS with no implementation, which turns the feature off.
        public static MachineCountersSource ForCurrentOS()
        {
            if (OperatingSystem.IsLinux())
            {
                return new LinuxMachineCountersSource();
            }
            if (OperatingSystem.IsMacOS())
            {
                return new MacMachineCountersSource();
            }
            if (OperatingSystem.IsWindows())
            {
                return new WindowsMachineCountersSource();
            }
            return null;
        }
    }

    public static class LinuxProcParser
    {
        // First line of /proc/stat: "cpu  user nice system idle iowait irq softirq steal guest guest_nice".
        // guest and guest_nice are already counted inside user and nice.
        public static bool TryParseStat(ReadOnlySpan<byte> text, out ulong busy, out ulong idle, out ulong ioWait, out ulong steal)
        {
            busy = idle = ioWait = steal = 0;
            if (!text.StartsWith("cpu "u8))
            {
                return false;
            }

            var line = FirstLine(text)[4..];
            Span<ulong> f = stackalloc ulong[8];
            int n = 0;
            while (n < f.Length)
            {
                line = line.TrimStart((byte)' ');
                if (!Utf8Parser.TryParse(line, out ulong value, out int consumed))
                {
                    break;
                }
                f[n++] = value;
                line = line[consumed..];
            }

            if (n < 4)
            {
                return false;
            }

            busy = f[0] + f[1] + f[2] + f[5] + f[6] + f[7];
            idle = f[3];
            ioWait = f[4];
            steal = f[7];
            return true;
        }

        public static bool TryParseMeminfo(ReadOnlySpan<byte> text, out ulong totalBytes, out ulong usedBytes, out ulong? swapTotalBytes, out ulong? swapUsedBytes)
        {
            usedBytes = 0;
            swapTotalBytes = swapUsedBytes = null;
            if (!TryFindKb(text, "MemTotal:"u8, out totalBytes) || !TryFindKb(text, "MemAvailable:"u8, out ulong available))
            {
                return false;
            }

            usedBytes = totalBytes > available ? totalBytes - available : 0;
            if (TryFindKb(text, "SwapTotal:"u8, out ulong swapTotal) && TryFindKb(text, "SwapFree:"u8, out ulong swapFree))
            {
                swapTotalBytes = swapTotal;
                swapUsedBytes = swapTotal > swapFree ? swapTotal - swapFree : 0;
            }
            return true;
        }

        // First line of /proc/pressure/{cpu,memory,io}: "some avg10=0.00 avg60=0.00 avg300=0.00 total=<µs>".
        public static bool TryParsePressureSome(ReadOnlySpan<byte> text, out ulong totalUs)
        {
            totalUs = 0;
            if (!text.StartsWith("some "u8))
            {
                return false;
            }

            var line = FirstLine(text);
            int at = line.IndexOf("total="u8);
            return at >= 0 && Utf8Parser.TryParse(line[(at + 6)..], out totalUs, out _);
        }

        private static ReadOnlySpan<byte> FirstLine(ReadOnlySpan<byte> text)
        {
            int nl = text.IndexOf((byte)'\n');
            return nl < 0 ? text : text[..nl];
        }

        private static bool TryFindKb(ReadOnlySpan<byte> text, ReadOnlySpan<byte> key, out ulong bytes)
        {
            bytes = 0;
            int at = text.IndexOf(key);
            if (at < 0 || (at > 0 && text[at - 1] != (byte)'\n'))
            {
                return false;
            }

            var rest = text[(at + key.Length)..].TrimStart((byte)' ');
            if (!Utf8Parser.TryParse(rest, out ulong kb, out _))
            {
                return false;
            }
            bytes = kb * 1024;
            return true;
        }
    }

    public sealed class LinuxMachineCountersSource : MachineCountersSource
    {
        private readonly byte[] _buffer = new byte[8192];
        private readonly string _stat;
        private readonly string _meminfo;
        private readonly string _psiCpu;
        private readonly string _psiMem;
        private readonly string _psiIo;
        private bool _psiAvailable;

        public LinuxMachineCountersSource(string procRoot = "/proc")
        {
            _stat = Path.Combine(procRoot, "stat");
            _meminfo = Path.Combine(procRoot, "meminfo");
            _psiCpu = Path.Combine(procRoot, "pressure", "cpu");
            _psiMem = Path.Combine(procRoot, "pressure", "memory");
            _psiIo = Path.Combine(procRoot, "pressure", "io");
            // Probe once so a kernel or container without PSI never pays for a failed open each tick.
            _psiAvailable = File.Exists(_psiCpu) && File.Exists(_psiMem) && File.Exists(_psiIo);
        }

        public override bool TryRead(out MachineCounters counters)
        {
            counters = default;
            try
            {
                long timestamp = Stopwatch.GetTimestamp();
                var utc = DateTime.UtcNow;
                if (!LinuxProcParser.TryParseStat(Read(_stat), out ulong busy, out ulong idle, out ulong ioWait, out ulong steal) ||
                    !LinuxProcParser.TryParseMeminfo(Read(_meminfo), out ulong memTotal, out ulong memUsed, out ulong? swapTotal, out ulong? swapUsed))
                {
                    return false;
                }

                ulong? psiCpu = null, psiMem = null, psiIo = null;
                if (_psiAvailable)
                {
                    _psiAvailable = TryReadPressure(_psiCpu, out psiCpu) && TryReadPressure(_psiMem, out psiMem) && TryReadPressure(_psiIo, out psiIo);
                    if (!_psiAvailable)
                    {
                        psiCpu = psiMem = psiIo = null;
                    }
                }

                counters = new MachineCounters
                {
                    TimestampTicks = timestamp,
                    UtcTime = utc,
                    CpuBusy = busy,
                    CpuIdle = idle,
                    CpuIoWait = ioWait,
                    CpuSteal = steal,
                    MemTotalBytes = memTotal,
                    MemUsedBytes = memUsed,
                    SwapTotalBytes = swapTotal,
                    SwapUsedBytes = swapUsed,
                    PsiCpuSomeUs = psiCpu,
                    PsiMemSomeUs = psiMem,
                    PsiIoSomeUs = psiIo,
                };
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool TryReadPressure(string path, out ulong? totalUs)
        {
            totalUs = null;
            try
            {
                if (!LinuxProcParser.TryParsePressureSome(Read(path), out ulong value))
                {
                    return false;
                }
                totalUs = value;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // One read is enough: procfs returns the whole file up to the buffer size, and only the
        // head of /proc/stat is parsed, so a many-core host's long file is never read in full.
        private ReadOnlySpan<byte> Read(string path)
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read);
            int read = RandomAccess.Read(handle, _buffer, 0);
            return _buffer.AsSpan(0, read);
        }
    }

    public sealed class MacMachineCountersSource : MachineCountersSource
    {
        private const int HOST_CPU_LOAD_INFO = 3;
        private const int HOST_VM_INFO64 = 4;
        private const uint HOST_CPU_LOAD_INFO_COUNT = 4;
        private const uint HOST_VM_INFO64_COUNT = 38;
        private static readonly byte[] s_swapUsageName = "vm.swapusage\0"u8.ToArray();
        private static readonly nuint s_swapUsageSize = (nuint)Marshal.SizeOf<XswUsage>();

        private readonly uint _host;
        private readonly ulong _memTotal;
        private readonly ulong _pageSize;

        public MacMachineCountersSource()
        {
            _host = mach_host_self();
            nuint len = sizeof(ulong);
            sysctlbyname("hw.memsize\0"u8.ToArray(), ref _memTotal, ref len, IntPtr.Zero, 0);
            int pageSize = 0;
            len = sizeof(int);
            sysctlbyname("hw.pagesize\0"u8.ToArray(), ref pageSize, ref len, IntPtr.Zero, 0);
            _pageSize = (ulong)pageSize;
        }

        public override bool TryRead(out MachineCounters counters)
        {
            counters = default;
            try
            {
                if (_memTotal == 0 || _pageSize == 0)
                {
                    return false;
                }

                long timestamp = Stopwatch.GetTimestamp();
                var utc = DateTime.UtcNow;
                var cpu = default(CpuLoadInfo);
                uint count = HOST_CPU_LOAD_INFO_COUNT;
                if (host_statistics(_host, HOST_CPU_LOAD_INFO, ref cpu, ref count) != 0)
                {
                    return false;
                }

                var vm = default(VmStatistics64);
                count = HOST_VM_INFO64_COUNT;
                if (host_statistics64(_host, HOST_VM_INFO64, ref vm, ref count) != 0)
                {
                    return false;
                }

                ulong usedPages = (ulong)vm.InternalPageCount + vm.WireCount + vm.CompressorPageCount;
                usedPages = usedPages > vm.PurgeableCount ? usedPages - vm.PurgeableCount : 0;

                var swap = default(XswUsage);
                nuint swapLen = s_swapUsageSize;
                bool hasSwap = sysctlbyname(s_swapUsageName, ref swap, ref swapLen, IntPtr.Zero, 0) == 0;

                counters = new MachineCounters
                {
                    TimestampTicks = timestamp,
                    UtcTime = utc,
                    CpuBusy = (ulong)cpu.User + cpu.System + cpu.Nice,
                    CpuIdle = cpu.Idle,
                    MemTotalBytes = _memTotal,
                    MemUsedBytes = Math.Min(usedPages * _pageSize, _memTotal),
                    SwapTotalBytes = hasSwap ? swap.Total : null,
                    SwapUsedBytes = hasSwap ? swap.Used : null,
                };
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CpuLoadInfo
        {
            public uint User, System, Idle, Nice;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VmStatistics64
        {
            public uint FreeCount, ActiveCount, InactiveCount, WireCount;
            public ulong ZeroFillCount, Reactivations, Pageins, Pageouts, Faults, CowFaults, Lookups, Hits, Purges;
            public uint PurgeableCount, SpeculativeCount;
            public ulong Decompressions, Compressions, Swapins, Swapouts;
            public uint CompressorPageCount, ThrottledCount, ExternalPageCount, InternalPageCount;
            public ulong TotalUncompressedPagesInCompressor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XswUsage
        {
            public ulong Total, Avail, Used;
            public uint PageSize;
            public int Encrypted;
        }

        [DllImport("libc")]
        private static extern uint mach_host_self();

        [DllImport("libc")]
        private static extern int host_statistics(uint host, int flavor, ref CpuLoadInfo info, ref uint count);

        [DllImport("libc")]
        private static extern int host_statistics64(uint host, int flavor, ref VmStatistics64 info, ref uint count);

        [DllImport("libc")]
        private static extern int sysctlbyname(byte[] name, ref ulong oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

        [DllImport("libc")]
        private static extern int sysctlbyname(byte[] name, ref int oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

        [DllImport("libc")]
        private static extern int sysctlbyname(byte[] name, ref XswUsage oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);
    }

    public sealed class WindowsMachineCountersSource : MachineCountersSource
    {
        public override bool TryRead(out MachineCounters counters)
        {
            counters = default;
            try
            {
                long timestamp = Stopwatch.GetTimestamp();
                var utc = DateTime.UtcNow;
                if (!GetSystemTimes(out long idle, out long kernel, out long user))
                {
                    return false;
                }

                var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (!GlobalMemoryStatusEx(ref mem))
                {
                    return false;
                }

                // Kernel time includes idle time.
                counters = new MachineCounters
                {
                    TimestampTicks = timestamp,
                    UtcTime = utc,
                    CpuBusy = (ulong)(kernel + user - idle),
                    CpuIdle = (ulong)idle,
                    MemTotalBytes = mem.TotalPhys,
                    MemUsedBytes = mem.TotalPhys - mem.AvailPhys,
                };
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    }
}
