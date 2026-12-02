using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Runner.Worker.MachineStats;
using Xunit;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class MachineStatsSamplerL0
    {
        private sealed class FakeSource : MachineCountersSource
        {
            private int _reads;
            public bool Throw { get; init; }
            public bool Fail { get; init; }
            public int Reads => Volatile.Read(ref _reads);

            public override bool TryRead(out MachineCounters counters)
            {
                int n = Interlocked.Increment(ref _reads);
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

        private MachineStatsSampler CreateSampler(TestHostContext hc, FakeSource source, TimeSpan interval)
        {
            var sampler = new MachineStatsSampler(source, interval);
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
        [InlineData(true, "false", "false", true)]
        [InlineData(null, "true", null, true)]
        [InlineData(null, null, "1", true)]
        [InlineData(null, "false", "true", false)]
        [InlineData(null, "not-a-bool", "true", true)]
        [InlineData(null, "", "", false)]
        [InlineData(null, null, null, false)]
        public void IsEnabled_ServerFlagThenJobEnvThenRunnerEnv(bool? serverFlag, string jobEnv, string processEnv, bool expected)
        {
            Assert.Equal(expected, MachineStatsSampler.IsEnabled(serverFlag, jobEnv, processEnv));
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
    }
}
