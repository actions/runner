using System;
using System.Collections.Generic;
using System.Diagnostics;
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
            public ManualResetEventSlim HoldLoopReads { get; init; }
            public bool? LoopReadOnPoolThread { get; private set; }
            public bool? LoopReadOnBackgroundThread { get; private set; }
            public int Reads => Volatile.Read(ref _reads);

            public override bool TryRead(out MachineCounters counters)
            {
                int n = Interlocked.Increment(ref _reads);
                if (n == 2)
                {
                    LoopReadOnPoolThread = Thread.CurrentThread.IsThreadPoolThread;
                    LoopReadOnBackgroundThread = Thread.CurrentThread.IsBackground;
                }
                if (n >= 2)
                {
                    HoldLoopReads?.Wait();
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

        private sealed class CountingSource : MachineCountersSource
        {
            private readonly MachineCountersSource _inner;
            private int _reads;
            public CountingSource(MachineCountersSource inner) => _inner = inner;
            public int Reads => Volatile.Read(ref _reads);

            public override bool TryRead(out MachineCounters counters)
            {
                Interlocked.Increment(ref _reads);
                return _inner.TryRead(out counters);
            }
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
        [InlineData(false, "true", "true", "true", false)]
        [InlineData(true, null, null, null, true)]
        [InlineData(true, "false", null, null, false)]
        [InlineData(true, null, "false", "true", false)]
        [InlineData(null, "true", null, null, true)]
        [InlineData(null, null, "true", null, true)]
        [InlineData(null, null, null, "1", true)]
        [InlineData(null, "false", "true", "true", false)]
        [InlineData(null, null, "false", "true", false)]
        [InlineData(null, "not-a-bool", "true", null, true)]
        [InlineData(null, "", "", "", false)]
        [InlineData(null, null, null, null, false)]
        public void IsEnabled_ServerKillSwitchThenMostSpecificSettingWins(bool? serverFlag, string workflowEnv, string vars, string runnerEnv, bool expected)
        {
            Assert.Equal(expected, MachineStatsSampler.IsEnabled(serverFlag, workflowEnv, vars, runnerEnv));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task StopAsync_MidIntervalReturnsFastWithASample()
        {
            using var hc = new TestHostContext(this);
            var sampler = CreateSampler(hc, new FakeSource(), TimeSpan.FromSeconds(1));

            sampler.Start();
            await Task.Delay(100);
            var stopwatch = Stopwatch.StartNew();
            var buckets = await sampler.StopAsync();
            stopwatch.Stop();

            Assert.True(stopwatch.ElapsedMilliseconds < 500, $"StopAsync took {stopwatch.ElapsedMilliseconds} ms");
            Assert.Equal(1, buckets.Total().Count);
            Assert.Equal(30, buckets.Total().CpuBusyAvg, 3);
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
        public async Task FailingReads_GiveUpAfterAFewTries()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource { Fail = true };
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 1 + MachineStatsSampler.MaxConsecutiveReadFailures);
            await Task.Delay(200);
            var buckets = await sampler.StopAsync();

            Assert.Equal(1 + MachineStatsSampler.MaxConsecutiveReadFailures, source.Reads);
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
        public async Task Sampling_RunsOnABackgroundThreadOutsideThePool()
        {
            using var hc = new TestHostContext(this);
            var source = new FakeSource();
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 2);
            await sampler.StopAsync();

            Assert.False(source.LoopReadOnPoolThread);
            Assert.True(source.LoopReadOnBackgroundThread);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task StopAsync_HungReadDoesNotHangTheJob()
        {
            using var hc = new TestHostContext(this);
            using var hold = new ManualResetEventSlim(false);
            var source = new FakeSource { HoldLoopReads = hold };
            var sampler = CreateSampler(hc, source, TimeSpan.FromMilliseconds(10), stopTimeout: TimeSpan.FromMilliseconds(200));

            sampler.Start();
            await WaitUntil(() => source.Reads >= 2);
            var stopwatch = Stopwatch.StartNew();
            var buckets = await sampler.StopAsync();
            stopwatch.Stop();
            hold.Set();

            Assert.Null(buckets);
            Assert.True(stopwatch.ElapsedMilliseconds < 2000, $"StopAsync took {stopwatch.ElapsedMilliseconds} ms");
        }

        // Compares process CPU while sampling real counters at 100 Hz against an idle window. The
        // limit sits between the measured cost and the cost of a thread pool timer loop.
        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async Task RealSampler_CostsLittleCpuPerWake()
        {
            var real = MachineCountersSource.ForCurrentOS();
            if (real == null)
            {
                return;
            }

            using var hc = new TestHostContext(this);
            var interval = TimeSpan.FromMilliseconds(10);
            var window = TimeSpan.FromSeconds(2);
            await MeasureSamplingCpuAsync(hc, real, interval, TimeSpan.FromMilliseconds(200));

            var costs = new List<double>();
            for (int round = 0; round < 3; round++)
            {
                var idle = await MeasureIdleCpuAsync(window);
                var (sampling, reads) = await MeasureSamplingCpuAsync(hc, real, interval, window);
                double usPerWake = (sampling - idle).TotalMilliseconds * 1000 / Math.Max(1, reads);
                costs.Add(usPerWake);
                _output.WriteLine($"round {round}: idle {idle.TotalMilliseconds:F1} ms, sampling {sampling.TotalMilliseconds:F1} ms over {reads} reads, {usPerWake:F0} us/wake");
            }

            costs.Sort();
            double median = costs[1];
            _output.WriteLine($"{real.GetType().Name}: median {median:F0} us/wake, {median / 10_000:F4}% of one CPU at 1 Hz");
            Assert.True(median < 500, $"median {median:F0} us per wake");
        }

        private static TimeSpan ProcessCpu()
        {
            using var process = Process.GetCurrentProcess();
            return process.TotalProcessorTime;
        }

        private static async Task<TimeSpan> MeasureIdleCpuAsync(TimeSpan window)
        {
            var before = ProcessCpu();
            await Task.Delay(window);
            return ProcessCpu() - before;
        }

        private static async Task<(TimeSpan Cpu, int Reads)> MeasureSamplingCpuAsync(TestHostContext hc, MachineCountersSource real, TimeSpan interval, TimeSpan window)
        {
            var source = new CountingSource(real);
            var sampler = CreateSampler(hc, source, interval);
            var before = ProcessCpu();
            sampler.Start();
            await Task.Delay(window);
            await sampler.StopAsync();
            return (ProcessCpu() - before, source.Reads);
        }
    }
}
