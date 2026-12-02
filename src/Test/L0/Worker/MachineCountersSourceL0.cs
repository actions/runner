using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using GitHub.Runner.Worker.MachineStats;
using Xunit;
using Xunit.Abstractions;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class MachineCountersSourceL0
    {
        private const string Stat4 =
            "cpu  17915576 51389 3659622 201004617 160132 0 202360 23406 0 0\n" +
            "cpu0 2313150 5537 960670 69672766 59176 0 38950 3186 0 0\n" +
            "cpu1 8500374 5063 1302788 3548676 22322 0 28809 8907 0 0\n" +
            "intr 758422744 27815115 0 0 0 40315080\n" +
            "ctxt 123456\n";

        private const string Meminfo =
            "MemTotal:       16365432 kB\n" +
            "MemFree:         3448984 kB\n" +
            "MemAvailable:    7841301 kB\n" +
            "Buffers:         5948447 kB\n" +
            "SwapCached:      3297899 kB\n" +
            "SwapTotal:       4194300 kB\n" +
            "SwapFree:        1001688 kB\n";

        private const string Pressure =
            "some avg10=1.23 avg60=0.88 avg300=0.40 total=123456789\n" +
            "full avg10=0.00 avg60=0.00 avg300=0.00 total=4567890\n";

        private readonly ITestOutputHelper _output;

        public MachineCountersSourceL0(ITestOutputHelper output)
        {
            _output = output;
        }

        private static ReadOnlySpan<byte> Ascii(string s) => Encoding.ASCII.GetBytes(s);

        private static byte[] ManyCoreStat(int cpus)
        {
            var sb = new StringBuilder("cpu  309266767 1740645 74480511 3203229093 2697231 0 3065137 238551 0 0\n");
            for (int i = 0; i < cpus; i++)
            {
                sb.Append($"cpu{i} 6962735 20208 373697 88669187 9810 0 27601 7219 0 0\n");
            }
            sb.Append("intr ").Append(string.Join(' ', Enumerable.Repeat("12345", 2000))).Append('\n');
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void ParseStat_SumsBusyFieldsFromFirstLineAndKeepsStealApart()
        {
            Assert.True(LinuxProcParser.TryParseStat(Ascii(Stat4), out ulong busy, out ulong idle, out ulong ioWait, out ulong steal));

            Assert.Equal(17915576UL + 51389 + 3659622 + 0 + 202360, busy);
            Assert.Equal(201004617UL, idle);
            Assert.Equal(160132UL, ioWait);
            Assert.Equal(23406UL, steal);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void ParseStat_ManyCoreFileOnlyNeedsTheHead()
        {
            byte[] head = ManyCoreStat(128).AsSpan(0, 8192).ToArray();

            Assert.True(LinuxProcParser.TryParseStat(head, out ulong busy, out ulong idle, out ulong ioWait, out _));
            Assert.Equal(309266767UL + 1740645 + 74480511 + 0 + 3065137, busy);
            Assert.Equal(3203229093UL, idle);
            Assert.Equal(2697231UL, ioWait);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void CountCpus_CountsThePerCpuLines()
        {
            Assert.Equal(2, LinuxProcParser.CountCpus(Ascii(Stat4)));
            Assert.Equal(128, LinuxProcParser.CountCpus(ManyCoreStat(128)));
            Assert.Equal(0, LinuxProcParser.CountCpus(Ascii("cpu  1 2 3 4\n")));
            Assert.Equal(0, LinuxProcParser.CountCpus(ReadOnlySpan<byte>.Empty));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void ParseStat_AcceptsOldKernelsAndRejectsGarbage()
        {
            Assert.True(LinuxProcParser.TryParseStat(Ascii("cpu  10 20 30 40\n"), out ulong busy, out ulong idle, out ulong ioWait, out _));
            Assert.Equal(60UL, busy);
            Assert.Equal(40UL, idle);
            Assert.Equal(0UL, ioWait);

            Assert.False(LinuxProcParser.TryParseStat(Ascii("cpu0 1 2 3 4 5 6 7 8\n"), out _, out _, out _, out _));
            Assert.False(LinuxProcParser.TryParseStat(Ascii("cpu  1 2\n"), out _, out _, out _, out _));
            Assert.False(LinuxProcParser.TryParseStat(ReadOnlySpan<byte>.Empty, out _, out _, out _, out _));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void ParseMeminfo_ConvertsKbAndDerivesUsed()
        {
            Assert.True(LinuxProcParser.TryParseMeminfo(Ascii(Meminfo), out ulong total, out ulong used, out ulong? swapTotal, out ulong? swapUsed));

            Assert.Equal(16365432UL * 1024, total);
            Assert.Equal((16365432UL - 7841301) * 1024, used);
            Assert.Equal(4194300UL * 1024, swapTotal);
            Assert.Equal((4194300UL - 1001688) * 1024, swapUsed);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void ParseMeminfo_SwapOffAndMissingFields()
        {
            Assert.True(LinuxProcParser.TryParseMeminfo(Ascii("MemTotal: 1000 kB\nMemAvailable: 400 kB\nSwapTotal: 0 kB\nSwapFree: 0 kB\n"), out _, out ulong used, out ulong? swapTotal, out ulong? swapUsed));
            Assert.Equal(600UL * 1024, used);
            Assert.Equal(0UL, swapTotal);
            Assert.Equal(0UL, swapUsed);

            Assert.True(LinuxProcParser.TryParseMeminfo(Ascii("MemTotal: 1000 kB\nMemAvailable: 400 kB\n"), out _, out _, out swapTotal, out swapUsed));
            Assert.Null(swapTotal);
            Assert.Null(swapUsed);

            Assert.False(LinuxProcParser.TryParseMeminfo(Ascii("MemTotal: 1000 kB\nMemFree: 400 kB\n"), out _, out _, out _, out _));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void ParsePressure_ReadsSomeTotal()
        {
            Assert.True(LinuxProcParser.TryParsePressureSome(Ascii(Pressure), out ulong total));
            Assert.Equal(123456789UL, total);

            Assert.False(LinuxProcParser.TryParsePressureSome(Ascii("full avg10=0.00 total=5\n"), out _));
            Assert.False(LinuxProcParser.TryParsePressureSome(Ascii("some avg10=0.00\nfull total=5\n"), out _));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void LinuxSource_ReadsProcFilesWithAndWithoutPressure()
        {
            string root = Path.Combine(AppContext.BaseDirectory, $"machine-stats-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root, "stat"), Stat4);
                File.WriteAllText(Path.Combine(root, "meminfo"), Meminfo);

                var source = new LinuxMachineCountersSource(root);
                Assert.Equal(2, source.CpuCount);
                Assert.True(source.TryRead(out var noPsi));
                Assert.Equal(201004617UL, noPsi.CpuIdle);
                Assert.Equal(16365432UL * 1024, noPsi.MemTotalBytes);
                Assert.Null(noPsi.PsiCpuSomeUs);
                Assert.Null(noPsi.PsiMemSomeUs);
                Assert.Null(noPsi.PsiIoSomeUs);

                Directory.CreateDirectory(Path.Combine(root, "pressure"));
                File.WriteAllText(Path.Combine(root, "pressure", "cpu"), Pressure);
                File.WriteAllText(Path.Combine(root, "pressure", "memory"), "some avg10=0.00 avg60=0.00 avg300=0.00 total=7\n");
                File.WriteAllText(Path.Combine(root, "pressure", "io"), "some avg10=0.00 avg60=0.00 avg300=0.00 total=9\n");

                Assert.True(source.TryRead(out var withPsi));
                Assert.Equal(123456789UL, withPsi.PsiCpuSomeUs);
                Assert.Equal(7UL, withPsi.PsiMemSomeUs);
                Assert.Equal(9UL, withPsi.PsiIoSomeUs);

                File.WriteAllText(Path.Combine(root, "pressure", "memory"), "garbage\n");
                Assert.True(source.TryRead(out var badMemPsi));
                Assert.Equal(16365432UL * 1024, badMemPsi.MemTotalBytes);
                Assert.Equal(123456789UL, badMemPsi.PsiCpuSomeUs);
                Assert.Null(badMemPsi.PsiMemSomeUs);
                Assert.Equal(9UL, badMemPsi.PsiIoSomeUs);

                File.WriteAllText(Path.Combine(root, "pressure", "memory"), "some avg10=0.00 avg60=0.00 avg300=0.00 total=8\n");
                Assert.True(source.TryRead(out var recovered));
                Assert.Equal(8UL, recovered.PsiMemSomeUs);

                File.Delete(Path.Combine(root, "stat"));
                Assert.False(source.TryRead(out _));
                Assert.ThrowsAny<IOException>(() => new LinuxMachineCountersSource(root));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(100, 150, 30, true, 80UL)]
        [InlineData(100, 100, 0, true, 0UL)]
        [InlineData(200, 150, 30, false, 0UL)]
        [InlineData(200, 150, 100, false, 0UL)]
        [InlineData(-1, 150, 30, false, 0UL)]
        [InlineData(0, -100, 200, false, 0UL)]
        [InlineData(0, 200, -100, false, 0UL)]
        public void WindowsBusyTicks_RejectsATornSystemTimesRead(long idle, long kernelIncludingIdle, long user, bool ok, ulong busy)
        {
            Assert.Equal(ok, WindowsMachineCountersSource.TryBusyTicks(idle, kernelIncludingIdle, user, out ulong actual));
            Assert.Equal(busy, actual);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void MacPageSize_UsesKernelPageSizeForHostVmStats()
        {
            string requested = null;
            int pageSize = MacMachineCountersSource.ReadHostPageSize(name =>
            {
                requested = name;
                return name == "vm.pagesize" ? 16_384 : 4_096;
            });

            Assert.Equal("vm.pagesize", requested);
            Assert.Equal(16_384, pageSize);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void RealSource_ReadIsCheapAndAllocatesLittle()
        {
            var source = MachineCountersSource.ForCurrentOS();
            Assert.True(source.CpuCount > 0, $"{source.GetType().Name} found {source.CpuCount} CPUs");

            const int warmup = 10;
            const int reads = 200;
            for (int i = 0; i < warmup; i++)
            {
                Assert.True(source.TryRead(out _), "warmup read failed");
            }

            var elapsed = new long[reads];
            bool allOk = true;
            MachineCounters last = default;
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < reads; i++)
            {
                long start = Stopwatch.GetTimestamp();
                allOk &= source.TryRead(out last);
                elapsed[i] = Stopwatch.GetTimestamp() - start;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            Array.Sort(elapsed);
            double medianUs = elapsed[reads / 2] * 1_000_000.0 / Stopwatch.Frequency;
            double p95Us = elapsed[reads * 95 / 100] * 1_000_000.0 / Stopwatch.Frequency;
            double bytesPerRead = (double)allocated / reads;
            string measured = $"{source.GetType().Name}: median {medianUs:F1} us, p95 {p95Us:F1} us, {bytesPerRead:F0} bytes/read over {reads} reads";
            _output.WriteLine(measured);

            Assert.True(allOk, $"a read failed; {measured}");
            Assert.True(last.MemTotalBytes > 0, $"mem total {last.MemTotalBytes}; {measured}");
            Assert.True(last.MemUsedBytes <= last.MemTotalBytes, $"mem used {last.MemUsedBytes} > total {last.MemTotalBytes}; {measured}");
            Assert.True(last.CpuBusy + last.CpuIdle > 0, $"cpu ticks all zero; {measured}");
            Assert.True(medianUs < 1000, $"median read must stay under 1 ms (0.1% of one core at 1 Hz); {measured}");
            Assert.True(bytesPerRead < 4096, $"read must allocate under 4 KB; {measured}");
        }
    }
}
