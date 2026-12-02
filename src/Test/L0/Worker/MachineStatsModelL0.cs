using System;
using System.Diagnostics;
using GitHub.Runner.Worker.MachineStats;
using Xunit;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class MachineStatsModelL0
    {
        private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static MachineCounters Counters(double seconds, ulong busy, ulong idle, ulong ioWait = 0, ulong steal = 0, ulong? psiCpu = null, ulong? psiMem = null, ulong? psiIo = null, ulong memUsed = 4UL << 30, ulong? swapUsed = 1UL << 20)
        {
            return new MachineCounters
            {
                TimestampTicks = (long)(seconds * Stopwatch.Frequency),
                UtcTime = T0.AddSeconds(seconds),
                CpuBusy = busy,
                CpuIdle = idle,
                CpuIoWait = ioWait,
                CpuSteal = steal,
                MemTotalBytes = 16UL << 30,
                MemUsedBytes = memUsed,
                SwapTotalBytes = 2UL << 30,
                SwapUsedBytes = swapUsed,
                PsiCpuSomeUs = psiCpu,
                PsiMemSomeUs = psiMem,
                PsiIoSomeUs = psiIo,
            };
        }

        private static MachineSample Sample(double second, double cpu, ulong memUsed = 1UL << 30, double seconds = 1, double? psiCpu = null)
        {
            return new MachineSample
            {
                StartUtc = T0.AddSeconds(second),
                EndUtc = T0.AddSeconds(second + seconds),
                MemoryUtc = T0.AddSeconds(second + seconds),
                Seconds = seconds,
                CpuTotalTicks = 100 * seconds,
                CpuBusyTicks = cpu * seconds,
                PsiCpuPct = psiCpu,
                PsiMemPct = psiCpu,
                PsiIoPct = psiCpu,
                MemTotalBytes = 16UL << 30,
                MemUsedBytes = memUsed,
            };
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void TryDerive_ComputesPercentagesFromDeltas()
        {
            var prev = Counters(10, busy: 1000, idle: 5000, ioWait: 100, steal: 10, psiCpu: 1_000_000, psiMem: 0, psiIo: 50);
            var cur = Counters(12, busy: 1300, idle: 5600, ioWait: 200, steal: 40, psiCpu: 1_500_000, psiMem: 0, psiIo: 50 + 2_000_000);

            Assert.True(MachineSample.TryDerive(in prev, in cur, out var s));

            Assert.Equal(2.0, s.Seconds, 6);
            Assert.Equal(100.0 * 300 / 1030, s.CpuBusyPct, 6);
            Assert.Equal(100.0 * 100 / 1030, s.CpuIoWaitPct, 6);
            Assert.Equal(100.0 * 30 / 1030, s.CpuStealPct, 6);
            Assert.Equal(4UL << 30, s.MemUsedBytes);
            Assert.Equal(16UL << 30, s.MemTotalBytes);
            Assert.Equal(1UL << 20, s.SwapUsedBytes);
            Assert.Equal(25.0, s.PsiCpuPct.Value, 3);
            Assert.Equal(0.0, s.PsiMemPct.Value, 3);
            Assert.Equal(100.0, s.PsiIoPct.Value, 3);
            Assert.Equal(T0.AddSeconds(10), s.StartUtc);
            Assert.Equal(T0.AddSeconds(12), s.EndUtc);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void TryDerive_NoPsiGivesNullPressure()
        {
            Assert.True(MachineSample.TryDerive(Counters(0, 0, 0), Counters(1, 10, 90), out var s));
            Assert.Null(s.PsiCpuPct);
            Assert.Null(s.PsiMemPct);
            Assert.Null(s.PsiIoPct);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void TryDerive_RejectsZeroCpuDeltaAndNonPositiveElapsed()
        {
            Assert.False(MachineSample.TryDerive(Counters(0, 100, 100), Counters(1, 100, 100), out _));
            Assert.False(MachineSample.TryDerive(Counters(1, 100, 100), Counters(1, 200, 200), out _));
            Assert.False(MachineSample.TryDerive(Counters(2, 100, 100), Counters(1, 200, 200), out _));
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData("busy")]
        [InlineData("idle")]
        [InlineData("steal")]
        public void TryDerive_RejectsCpuCounterGoingBackwards(string counter)
        {
            var prev = Counters(0, busy: 1000, idle: 1000, steal: 100);
            var cur = Counters(1,
                busy: counter == "busy" ? 999UL : 2000,
                idle: counter == "idle" ? 999UL : 2000,
                steal: counter == "steal" ? 99UL : 200);

            Assert.False(MachineSample.TryDerive(in prev, in cur, out _));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void TryDerive_PressureGoingBackwardsDropsOnlyThePressure()
        {
            var prev = Counters(0, busy: 1000, idle: 1000, psiCpu: 1000, psiMem: 1000, psiIo: 1000);
            var cur = Counters(1, busy: 1250, idle: 1750, psiCpu: 501_000, psiMem: 999, psiIo: 1000);

            Assert.True(MachineSample.TryDerive(in prev, in cur, out var s));
            Assert.Equal(25.0, s.CpuBusyPct, 6);
            Assert.Equal(4UL << 30, s.MemUsedBytes);
            Assert.Equal(50.0, s.PsiCpuPct.Value, 3);
            Assert.Null(s.PsiMemPct);
            Assert.Equal(0.0, s.PsiIoPct.Value, 3);

            var buckets = new MachineStatsBuckets();
            buckets.Add(in s);
            var total = buckets.Total();
            Assert.Equal(1, total.Count);
            Assert.Equal(25.0, total.CpuBusyAvg, 6);
            Assert.False(total.HasPsi);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void TryDerive_PressureAndMemorySurviveInvalidCpuDelta()
        {
            var prev = Counters(0, busy: 100, idle: 100, psiCpu: 0, psiMem: 0, psiIo: 0);
            var cur = Counters(1, busy: 99, idle: 200, psiCpu: 500_000, psiMem: 250_000, psiIo: 100_000, memUsed: 8UL << 30, swapUsed: 2UL << 30);

            Assert.False(MachineSample.TryDerive(in prev, in cur, out var sample));
            Assert.Equal<double?>(50.0, sample.PsiCpuPct);

            var buckets = new MachineStatsBuckets();
            buckets.Add(in sample);
            var total = buckets.Total();

            Assert.Equal(0, total.Count);
            Assert.Equal(1, total.MemoryCount);
            Assert.True(total.HasPsi);
            Assert.Equal(50.0, total.PsiCpuAvg, 6);
            Assert.Equal(8UL << 30, total.MemUsedMax);
            Assert.Equal(2UL << 30, total.SwapUsedMax);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void TryDerive_IoWaitDecreaseCountsAsZeroIoWait()
        {
            Assert.True(MachineSample.TryDerive(Counters(0, 100, 100, ioWait: 50), Counters(1, 150, 250, ioWait: 40), out var s));
            Assert.Equal(0.0, s.CpuIoWaitPct);
            Assert.Equal(25.0, s.CpuBusyPct, 6);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_TotalReportsAverageAndPeak()
        {
            var buckets = new MachineStatsBuckets();
            buckets.Add(Sample(0, 10, memUsed: 1UL << 30));
            buckets.Add(Sample(1, 90, memUsed: 3UL << 30));
            buckets.Add(Sample(2, 20, memUsed: 2UL << 30));

            var total = buckets.Total();

            Assert.Equal(3, total.Count);
            Assert.Equal(40.0, total.CpuBusyAvg, 6);
            Assert.Equal(90.0, total.CpuBusyMax);
            Assert.Equal(3UL << 30, total.MemUsedMax);
            Assert.Equal(T0, total.FirstUtc);
            Assert.Equal(T0.AddSeconds(3), total.LastUtc);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_AveragesWeighEachSampleByItsDuration()
        {
            var buckets = new MachineStatsBuckets(capacity: 2);
            buckets.Add(Sample(0, 100, psiCpu: 50));
            buckets.Add(Sample(1, 0, seconds: 0.5));
            buckets.Add(Sample(1.5, 0, seconds: 0.1, psiCpu: 100));

            var total = buckets.Total();

            Assert.Equal(2, buckets.SamplesPerBucket);
            Assert.Equal(3, total.Count);
            Assert.Equal(1.6, total.Seconds, 6);
            Assert.Equal(100.0 / 1.6, total.CpuBusyAvg, 6);
            Assert.True(total.HasPsi);
            Assert.Equal((50.0 + 10.0) / 1.1, total.PsiCpuAvg, 6);
            Assert.Equal((50.0 + 10.0) / 1.1, total.PsiIoAvg, 6);
            Assert.False(new MachineStatsBuckets().Total().HasPsi);
            Assert.Equal(0, new MachineStatsBuckets().Total().CpuBusyAvg);
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(0.1)]
        [InlineData(1.0)]
        public void Buckets_CpuUsesCounterDeltasAndPressureUsesElapsedTime(double lastSeconds)
        {
            var baseline = Counters(0, 0, 0, psiCpu: 0, psiMem: 0, psiIo: 0);
            var busy = Counters(1, 100, 0, psiCpu: 500_000, psiMem: 0, psiIo: 0);
            var idle = Counters(1.5, 100, 50);
            var final = Counters(1.5 + lastSeconds, 100, 55, ioWait: 3, steal: 2);
            Assert.True(MachineSample.TryDerive(baseline, busy, out var first));
            Assert.True(MachineSample.TryDerive(busy, idle, out var second));
            Assert.True(MachineSample.TryDerive(idle, final, out var last));
            var buckets = new MachineStatsBuckets(capacity: 2);
            buckets.Add(first);
            buckets.Add(second);
            buckets.Add(last);

            var total = buckets.Total();
            var window = buckets.Window(T0, final.UtcTime);

            Assert.Equal(2, buckets.SamplesPerBucket);
            Assert.Equal(3, total.Count);
            Assert.Equal(1.5 + lastSeconds, total.Seconds, 6);
            Assert.Equal(100.0 * 100 / 160, total.CpuBusyAvg, 6);
            Assert.Equal(100.0 * 3 / 160, total.CpuIoWaitAvg, 6);
            Assert.Equal(100.0 * 2 / 160, total.CpuStealAvg, 6);
            Assert.Equal(total.CpuBusyAvg, window.CpuBusyAvg);
            Assert.Equal(50, total.PsiCpuAvg);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_ShortFinalIntervalDoesNotHalveTheCpuAverage()
        {
            var baseline = Counters(0, 0, 0);
            var busy = Counters(1, 100, 0);
            var idle = Counters(1.1, 100, 10);
            Assert.True(MachineSample.TryDerive(baseline, busy, out var first));
            Assert.True(MachineSample.TryDerive(busy, idle, out var last));
            var buckets = new MachineStatsBuckets();
            buckets.Add(first);
            buckets.Add(last);

            Assert.Equal(100.0 * 100 / 110, buckets.Total().CpuBusyAvg, 6);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_OverflowKeepsCountAveragePeakAndBound()
        {
            var buckets = new MachineStatsBuckets(capacity: 8);
            for (int i = 0; i < 1000; i++)
            {
                buckets.Add(Sample(i, i == 777 ? 100 : 50));
            }

            var total = buckets.Total();

            Assert.True(buckets.BucketCount <= 8, $"{buckets.BucketCount} buckets in use for capacity 8");
            Assert.Equal(128, buckets.SamplesPerBucket);
            Assert.Equal(1000, total.Count);
            Assert.Equal(100.0, total.CpuBusyMax);
            Assert.Equal(50.05, total.CpuBusyAvg, 6);
            Assert.Equal(T0, total.FirstUtc);
            Assert.Equal(T0.AddSeconds(1000), total.LastUtc);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_MemoryOnlyObservationsStayBoundedWithoutCountingCpuSamples()
        {
            var buckets = new MachineStatsBuckets(capacity: 8);
            for (int i = 0; i < 1000; i++)
            {
                var observation = new MachineSample
                {
                    StartUtc = T0.AddSeconds(i),
                    EndUtc = T0.AddSeconds(i),
                    MemoryUtc = T0.AddSeconds(i),
                    MemTotalBytes = 1000,
                    MemUsedBytes = (ulong)i,
                    SwapUsedBytes = (ulong)i,
                };
                buckets.Add(in observation);
            }

            var total = buckets.Total();

            Assert.True(buckets.BucketCount <= 8);
            Assert.True(buckets.SamplesPerBucket > 1);
            Assert.Equal(0, total.Count);
            Assert.Equal(1000, total.MemoryCount);
            Assert.Equal(999UL, total.MemUsedMax);
            Assert.Equal(999UL, total.SwapUsedMax);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_WindowSelectsOnlyOverlappingSamples()
        {
            var buckets = new MachineStatsBuckets();
            for (int i = 0; i < 10; i++)
            {
                buckets.Add(Sample(i, i < 5 ? 10 : 80));
            }

            var early = buckets.Window(T0, T0.AddSeconds(5));
            var late = buckets.Window(T0.AddSeconds(5), T0.AddSeconds(10));
            var shortStep = buckets.Window(T0.AddSeconds(7.2), T0.AddSeconds(7.4));
            var outside = buckets.Window(T0.AddSeconds(20), T0.AddSeconds(30));

            Assert.Equal(5, early.Count);
            Assert.Equal(10.0, early.CpuBusyMax);
            Assert.Equal(5, late.Count);
            Assert.Equal(80.0, late.CpuBusyAvg, 6);
            Assert.Equal(1, shortStep.Count);
            Assert.Equal(0, outside.Count);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_OverlappingWindowsEachGetTheirOwnStats()
        {
            var buckets = new MachineStatsBuckets();
            for (int i = 0; i < 10; i++)
            {
                buckets.Add(Sample(i, i * 10));
            }

            var main = buckets.Window(T0, T0.AddSeconds(10));
            var background = buckets.Window(T0.AddSeconds(2), T0.AddSeconds(4));

            Assert.Equal(10, main.Count);
            Assert.Equal(90.0, main.CpuBusyMax);
            Assert.Equal(2, background.Count);
            Assert.Equal(25.0, background.CpuBusyAvg, 6);
            Assert.Equal(30.0, background.CpuBusyMax);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_ColumnsAreTimeOrderedAndBounded()
        {
            var buckets = new MachineStatsBuckets();
            for (int i = 0; i < 120; i++)
            {
                buckets.Add(Sample(i, i < 60 ? 0 : 100));
            }

            var columns = buckets.Columns(60);

            Assert.Equal(60, columns.Length);
            Assert.All(columns[..30], c => Assert.Equal(0.0, c.CpuBusyMax));
            Assert.All(columns[30..], c => Assert.Equal(100.0, c.CpuBusyMax));
            Assert.Equal(10, buckets.Columns(10).Length);
            Assert.Empty(new MachineStatsBuckets().Columns(60));
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(2)]
        [InlineData(1024)]
        public void Buckets_ColumnsUseTimeThroughUnevenIntervalsAndCompaction(int capacity)
        {
            var buckets = new MachineStatsBuckets(capacity);
            buckets.Add(Sample(0, 100));
            buckets.Add(Sample(1, 0, seconds: 10));
            buckets.Add(Sample(11, 50));

            var columns = buckets.Columns(12);

            Assert.Equal(12, columns.Length);
            Assert.Equal(100, columns[0].CpuBusyMax);
            Assert.All(columns[1..11], c => Assert.Equal(capacity == 2 ? 100 : 0, c.CpuBusyMax));
            Assert.Equal(50, columns[11].CpuBusyMax);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_ColumnsKeepGapsAndPeaksAtColumnBoundaries()
        {
            var buckets = new MachineStatsBuckets();
            buckets.Add(Sample(0, 10));
            buckets.Add(Sample(2.5, 100, seconds: 0.1));
            buckets.Add(Sample(3, 20));

            var columns = buckets.Columns(4);

            Assert.Equal(4, columns.Length);
            Assert.Equal(10, columns[0].CpuBusyMax);
            Assert.Equal(0, columns[1].Count);
            Assert.Equal(100, columns[2].CpuBusyMax);
            Assert.Equal(20, columns[3].CpuBusyMax);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Buckets_SevenDaysAt1HzStayBoundedAndDoNotAllocatePerSample()
        {
            const int sevenDays = 7 * 24 * 60 * 60;
            const int peakAt = 3 * 24 * 60 * 60 + 1234;
            const long runtimeNoiseBudget = 16 * 1024;
            var buckets = new MachineStatsBuckets();

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < sevenDays; i++)
            {
                buckets.Add(Sample(i, i == peakAt ? 100 : 20, memUsed: i == peakAt ? 15UL << 30 : 2UL << 30));
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            var total = buckets.Total();
            Assert.True(buckets.BucketCount <= MachineStatsBuckets.DefaultCapacity, $"{buckets.BucketCount} buckets in use after 7 days");
            Assert.Equal(sevenDays, total.Count);
            Assert.Equal(100.0, total.CpuBusyMax);
            Assert.Equal(15UL << 30, total.MemUsedMax);
            Assert.True(allocated <= runtimeNoiseBudget, $"Add allocated {allocated} bytes over {sevenDays} samples");
        }
    }
}
