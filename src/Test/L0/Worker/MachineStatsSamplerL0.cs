using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Runner.Worker.MachineStats;
using Xunit;
using Xunit.Abstractions;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class MachineStatsSamplerL0
    {
        private readonly ITestOutputHelper _output;

        public MachineStatsSamplerL0(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class FakeSource : MachineCountersSource
        {
            private int _reads;
            public bool Throw { get; init; }
            public bool Fail { get; init; }
            public bool ThrowOnCpuCount { get; init; }
            public bool ProcessorGroup { get; init; }
            public bool LinuxProcView { get; init; }
            public int HoldRead { get; init; }
            public ManualResetEventSlim Hold { get; init; }
            public (int Id, string Name, bool IsBackground, bool IsThreadPoolThread)? ReadThread { get; private set; }
            public int Reads => Volatile.Read(ref _reads);

            public override int CpuCount => ThrowOnCpuCount ? throw new InvalidOperationException("no cpus") : 4;

            public override bool CpuIsProcessorGroup => ProcessorGroup;

            public override bool UsesLinuxProcView => LinuxProcView;

            public override bool TryRead(out MachineCounters counters)
            {
                int n = Interlocked.Increment(ref _reads);
                if (n == 1)
                {
                    var thread = Thread.CurrentThread;
                    ReadThread = (thread.ManagedThreadId, thread.Name, thread.IsBackground, thread.IsThreadPoolThread);
                }
                if (n == HoldRead)
                {
                    Hold.Wait();
                }
                if (Throw)
                {
                    throw new InvalidOperationException("boom");
                }
                counters = new MachineCounters
                {
                    TimestampTicks = Stopwatch.GetTimestamp(),
                    UtcTime = DateTime.UtcNow,
                    CpuBusy = (ulong)n * 30,
                    CpuIdle = (ulong)n * 70,
                    MemTotalBytes = 1000,
                    MemUsedBytes = 400,
                };
                return !Fail;
            }
        }

        private sealed class InvalidCpuSource : MachineCountersSource
        {
            private int _reads;

            public int Reads => Volatile.Read(ref _reads);

            public override int CpuCount => 4;

            public override bool TryRead(out MachineCounters counters)
            {
                int n = Interlocked.Increment(ref _reads);
                counters = new MachineCounters
                {
                    TimestampTicks = (long)n * Stopwatch.Frequency,
                    UtcTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(n),
                    CpuBusy = (ulong)(100 - n),
                    CpuIdle = (ulong)n * 100,
                    MemTotalBytes = 16UL << 30,
                    MemUsedBytes = n == 1 ? 8UL << 30 : 2UL << 30,
                    SwapTotalBytes = 4UL << 30,
                    SwapUsedBytes = n == 1 ? 1UL << 30 : 10UL << 20,
                };
                return true;
            }
        }

        private sealed class ThreadCpuSource : MachineCountersSource
        {
            private readonly MachineCountersSource _inner;
            private readonly int _fromRead;
            private readonly int _toRead;
            private readonly TaskCompletionSource<TimeSpan> _cpu = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _reads;
            private TimeSpan _start;

            public ThreadCpuSource(MachineCountersSource inner, int fromRead, int toRead)
            {
                _inner = inner;
                _fromRead = fromRead;
                _toRead = toRead;
            }

            public Task<TimeSpan> Cpu => _cpu.Task;

            public override int CpuCount => _inner.CpuCount;

            public override bool CpuIsProcessorGroup => _inner.CpuIsProcessorGroup;

            public override bool UsesLinuxProcView => _inner.UsesLinuxProcView;

            public override bool TryRead(out MachineCounters counters)
            {
                try
                {
                    int n = ++_reads;
                    if (n == _fromRead)
                    {
                        _start = ThreadCpuTime();
                    }
                    else if (n == _toRead)
                    {
                        _cpu.TrySetResult(ThreadCpuTime() - _start);
                    }
                }
                catch (Exception ex)
                {
                    _cpu.TrySetException(ex);
                    throw;
                }
                return _inner.TryRead(out counters);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Timespec
        {
            public long Seconds;
            public long Nanoseconds;
        }

        [DllImport("libc", EntryPoint = "clock_gettime", SetLastError = true)]
        private static extern int ClockGetTime(int clockId, out Timespec time);

        private static TimeSpan ThreadCpuTime()
        {
            int threadCpuClock = OperatingSystem.IsMacOS() ? 16 : 3;
            if (ClockGetTime(threadCpuClock, out var time) != 0)
            {
                throw new InvalidOperationException($"clock_gettime failed with errno {Marshal.GetLastWin32Error()}");
            }
            return TimeSpan.FromTicks(time.Seconds * TimeSpan.TicksPerSecond + time.Nanoseconds / 100);
        }

        private static MachineStatsSampler CreateSampler(TestHostContext hc, MachineCountersSource source, TimeSpan interval, TimeSpan? stopTimeout = null)
        {
            var sampler = new MachineStatsSampler(source, interval, stopTimeout);
            sampler.Initialize(hc);
            return sampler;
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            var deadline = Stopwatch.StartNew();
            while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(10);
            }
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(false, "true", "true", false)]
        [InlineData(true, null, null, true)]
        [InlineData(true, "false", null, false)]
        [InlineData(true, null, "false", false)]
        [InlineData(true, "", "false", false)]
        [InlineData(null, "true", null, true)]
        [InlineData(null, null, "1", true)]
        [InlineData(null, "false", "true", false)]
        [InlineData(null, "true", "false", true)]
        [InlineData(null, "not-a-bool", "true", true)]
        [InlineData(null, "", "", false)]
        [InlineData(null, null, null, false)]
        public void IsEnabled_ServerKillSwitchThenMostSpecificSettingWins(bool? serverFlag, string workflowEnv, string runnerEnv, bool expected)
        {
            Assert.Equal(expected, MachineStatsSampler.IsEnabled(serverFlag, workflowEnv, runnerEnv));
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task StopAsync_MidIntervalReturnsFastWithASample(bool processorGroup, bool linuxProcView)
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource { ProcessorGroup = processorGroup, LinuxProcView = linuxProcView };
            var sampler = CreateSampler(hc, source, TimeSpan.FromHours(1));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 1);
            var stopwatch = Stopwatch.StartNew();
            var buckets = await sampler.StopAsync();
            stopwatch.Stop();

            Assert.True(stopwatch.ElapsedMilliseconds < 2000, $"StopAsync took {stopwatch.ElapsedMilliseconds} ms");
            Assert.Equal(2, source.Reads);
            Assert.Equal(4, buckets.CpuCount);
            Assert.Equal(processorGroup, buckets.CpuIsProcessorGroup);
            Assert.Equal(linuxProcView, buckets.UsesLinuxProcView);
            Assert.Equal(1, buckets.Total().Count);
            Assert.Equal(30, buckets.Total().CpuBusyAvg, 3);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task Sampling_MemorySnapshotsIncludeBaselineWithoutCpuSamples()
        {
            using var hc = new TestHostContext(this);
            var source = new InvalidCpuSource();
            var sampler = CreateSampler(hc, source, TimeSpan.FromHours(1));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 1);
            var buckets = await sampler.StopAsync();
            var total = buckets.Total();

            Assert.Equal(2, source.Reads);
            Assert.Equal(0, total.Count);
            Assert.Equal(2, total.MemoryCount);
            Assert.Equal(8UL << 30, total.MemUsedMax);
            Assert.Equal(1UL << 30, total.SwapUsedMax);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task Sampling_AddsOneSamplePerTick()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource();
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(20));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 6);
            var buckets = await sampler.StopAsync();

            Assert.True(source.Reads >= 6, $"only {source.Reads} reads in 10 s");
            Assert.Equal(source.Reads - 1, buckets.Total().Count);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task ThrowingSource_StopsSamplingSilently()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource { Throw = true };
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            await Task.Delay(200);
            var buckets = await sampler.StopAsync();

            Assert.Equal(1, source.Reads);
            Assert.Equal(0, buckets.Total().Count);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task SourceThatCannotStart_ReportsNothing()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource { ThrowOnCpuCount = true };
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            await Task.Delay(100);

            Assert.Null(await sampler.StopAsync());
            Assert.Equal(0, source.Reads);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task FailingReads_GiveUpAfterAFewTries()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource { Fail = true };
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            await WaitUntil(() => source.Reads >= MachineStatsSampler.MaxConsecutiveReadFailures);
            await Task.Delay(200);
            var buckets = await sampler.StopAsync();

            Assert.Equal(MachineStatsSampler.MaxConsecutiveReadFailures, source.Reads);
            Assert.Equal(0, buckets.Total().Count);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task StopWithoutStart_ReturnsNull()
        {
            using var hc = new TestHostContext(this);
            var sampler = CreateSampler(hc, new FakeSource(), TimeSpan.FromSeconds(1));

            Assert.Null(await sampler.StopAsync());
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task EveryRead_RunsOnADedicatedBackgroundThread()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource();
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 1);
            await sampler.StopAsync();

            var thread = Assert.NotNull(source.ReadThread);
            Assert.NotEqual(Environment.CurrentManagedThreadId, thread.Id);
            Assert.False(thread.IsThreadPoolThread);
            Assert.True(thread.IsBackground);
            Assert.Equal("MachineStatsSampler", thread.Name);
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(1, 3_600_000, 1)]
        [InlineData(2, 10, 2)]
        [InlineData(2, 3_600_000, 1)]
        public async Task HungRead_NeverHoldsUpTheJob(int hungRead, int intervalMs, int readsBeforeStop)
        {
            using var hc = new TestHostContext(this);
            using var hold = new ManualResetEventSlim(false);
            var source = new FakeSource { HoldRead = hungRead, Hold = hold };
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(intervalMs), stopTimeout: TimeSpan.FromMilliseconds(200));

            var start = Stopwatch.StartNew();
            sampler.Start();
            start.Stop();
            await WaitUntil(() => source.Reads >= readsBeforeStop);
            var stop = Stopwatch.StartNew();
            var buckets = await sampler.StopAsync();
            stop.Stop();
            hold.Set();

            Assert.True(start.ElapsedMilliseconds < 1000, $"Start took {start.ElapsedMilliseconds} ms");
            Assert.Null(buckets);
            Assert.True(stop.ElapsedMilliseconds < 2000, $"StopAsync took {stop.ElapsedMilliseconds} ms");
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task RealSampler_CostsLittleCpuPerWake()
        {
            if (OperatingSystem.IsWindows())
            {
                _output.WriteLine("Windows charges thread CPU time in whole scheduler quanta; RealSource_ReadIsCheapAndAllocatesLittle covers the read cost.");
                return;
            }

            const int fromRead = 21;
            const int wakes = 100;
            using var hc = new TestHostContext(this);
            var real = MachineCountersSource.ForCurrentOS();
            var source = new ThreadCpuSource(real, fromRead, fromRead + wakes);
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            var cpu = await source.Cpu.WaitAsync(TimeSpan.FromSeconds(30));
            var buckets = await sampler.StopAsync();

            double usPerWake = cpu.TotalMilliseconds * 1000 / wakes;
            string measured = $"{real.GetType().Name}: {usPerWake:F0} us of sampler-thread CPU per wake over {wakes} wakes, {usPerWake / 10_000:F4}% of one CPU at 1 Hz";
            _output.WriteLine(measured);
            Assert.True(buckets?.Total().Count > 0, $"no samples; {measured}");
            Assert.True(usPerWake < 1000, $"a wake must stay under 1 ms of CPU (0.1% of one CPU at 1 Hz); {measured}");
        }
    }
}
