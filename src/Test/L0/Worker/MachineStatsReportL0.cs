using System;
using System.Collections.Generic;
using System.Linq;
using GitHub.Actions.RunService.WebApi;
using GitHub.Runner.Worker.MachineStats;
using Xunit;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class MachineStatsReportL0
    {
        private const ulong GB = 1024UL * 1024 * 1024;
        private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static MachineSample Sample(int second, double cpu, ulong memUsed, double ioWait = 0, double? psiCpu = null, ulong? swap = 0)
        {
            return new MachineSample
            {
                StartUtc = T0.AddSeconds(second),
                EndUtc = T0.AddSeconds(second + 1),
                CpuBusyPct = cpu,
                CpuIoWaitPct = ioWait,
                MemTotalBytes = 16 * GB,
                MemUsedBytes = memUsed,
                SwapUsedBytes = swap,
                PsiCpuPct = psiCpu,
                PsiMemPct = psiCpu.HasValue ? 0 : null,
                PsiIoPct = psiCpu.HasValue ? 0 : null,
            };
        }

        private static MachineStatsBuckets TwoPhaseJob(double? psiCpu = null)
        {
            var buckets = new MachineStatsBuckets();
            for (int i = 0; i < 10; i++)
            {
                buckets.Add(Sample(i, 10, 2 * GB, ioWait: 4, psiCpu: psiCpu));
            }
            for (int i = 10; i < 20; i++)
            {
                buckets.Add(Sample(i, 90, 8 * GB, ioWait: 0, psiCpu: psiCpu));
            }
            return buckets;
        }

        private static StepResult Step(int number, string name, int startSecond, int endSecond)
        {
            return new StepResult { Number = number, Name = name, StartedAt = T0.AddSeconds(startSecond), CompletedAt = T0.AddSeconds(endSecond) };
        }

        private static readonly StepResult[] TwoSteps =
        {
            Step(1, "Checkout", 0, 10),
            Step(2, "Build", 10, 20),
        };

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Headline_SummarizesCpuMemorySwapAndSampleCount()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, cpuCount: 4, inContainer: false, hasIoWait: false);

            Assert.Equal("Machine stats: CPU avg 50% peak 90% of 4 CPUs, memory peak 8.0 GB of 16.0 GB (50%), swap peak 0 B, 20 samples", lines[0]);
            Assert.Equal("##[group]Machine stats", lines[1]);
            Assert.Equal("##[endgroup]", lines[^1]);
            Assert.Contains("Scope: host-wide (all processes on this machine)", lines);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_EachGetTheirOwnWindowStats()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, cpuCount: 4, inContainer: false, hasIoWait: true);

            string checkout = Assert.Single(lines, l => l.TrimStart().StartsWith("Checkout"));
            string build = Assert.Single(lines, l => l.TrimStart().StartsWith("Build"));
            Assert.Contains("10s", checkout);
            Assert.Contains("10% (0.4 CPUs)", checkout);
            Assert.Contains("2.0 GB", checkout);
            Assert.EndsWith("4%", checkout);
            Assert.Contains("90% (3.6 CPUs)", build);
            Assert.Contains("8.0 GB", build);
            Assert.EndsWith("0%", build);
            Assert.Contains(lines, l => l.TrimStart().StartsWith("Step") && l.Contains("(of 4 CPUs)") && l.Contains("IO wait avg"));
            Assert.Contains("CPU iowait avg 2% peak 4%, steal avg 0%", lines);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Sparklines_ShowTheShapeOfTheJob()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, cpuCount: 4, inContainer: false, hasIoWait: false);

            string cpu = Assert.Single(lines, l => l.StartsWith("CPU     "));
            string memory = Assert.Single(lines, l => l.StartsWith("Memory  "));
            Assert.Equal("CPU     " + new string('▂', 10) + new string('▇', 10), cpu);
            Assert.Equal("Memory  " + new string('▂', 10) + new string('▅', 10), memory);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Container_SaysHostWideAndDropsCpuCounts()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, cpuCount: 4, inContainer: true, hasIoWait: false);

            Assert.StartsWith("Machine stats: CPU avg 50% peak 90%, memory peak", lines[0]);
            Assert.Contains("Scope: the runner is in a container; numbers are host-wide and may include other workloads", lines);
            Assert.DoesNotContain(lines, l => l.Contains("CPUs"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Pressure_ShownOnlyWhenAvailable()
        {
            var withPsi = MachineStatsReport.Format(TwoPhaseJob(psiCpu: 12), TwoSteps, 4, false, true);
            var withoutPsi = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, 4, false, true);

            Assert.Contains("Pressure (share of time some tasks stalled): cpu avg 12% peak 12%, memory avg 0% peak 0%, io avg 0% peak 0%", withPsi);
            Assert.DoesNotContain(withoutPsi, l => l.StartsWith("Pressure"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_HostileOrMissingDataStaysSafe()
        {
            var steps = new[]
            {
                Step(1, "##[group]" + new string('x', 100), 0, 5),
                Step(2, "line one\nline two", 5, 6),
                new StepResult { Number = 3, Name = "never ran", StartedAt = null, CompletedAt = null },
                Step(4, "after the job", 100, 101),
                null,
            };

            var lines = MachineStatsReport.Format(TwoPhaseJob(), steps, 4, false, false);

            Assert.DoesNotContain(lines, l => l.Contains("never ran"));
            Assert.Single(lines, l => l.StartsWith("##[group]"));
            string longName = Assert.Single(lines, l => l.Contains("##[group]xxx"));
            Assert.Contains("…", longName);
            Assert.Contains(lines, l => l.Contains("line one line two"));
            Assert.Contains(lines, l => l.Contains("after the job") && l.Contains("-"));
            Assert.DoesNotContain(lines, l => l.Contains('\n'));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void NoSamples_GivesOneLineAndNullBucketsGiveNothing()
        {
            Assert.Equal(new[] { "Machine stats: no samples collected" }, MachineStatsReport.Format(new MachineStatsBuckets(), null, 4, false, false));
            Assert.Empty(MachineStatsReport.Format(null, TwoSteps, 4, false, false));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void NoSwapOnTheOs_OmitsSwap()
        {
            var buckets = new MachineStatsBuckets();
            buckets.Add(Sample(0, 50, 4 * GB, swap: null));

            var lines = MachineStatsReport.Format(buckets, Array.Empty<StepResult>(), 2, false, false);

            Assert.DoesNotContain("swap", lines[0]);
            Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("Step"));
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(0, "0s")]
        [InlineData(59, "59s")]
        [InlineData(72, "1m 12s")]
        [InlineData(3720, "1h 02m")]
        [InlineData(-5, "0s")]
        public void Duration_IsHumanReadable(int seconds, string expected)
        {
            Assert.Equal(expected, MachineStatsReport.Duration(TimeSpan.FromSeconds(seconds)));
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(0UL, "0 B")]
        [InlineData(1536UL, "2 KB")]
        [InlineData(5UL * 1024 * 1024, "5 MB")]
        [InlineData(5UL * 1024 * 1024 * 1024 + 100UL * 1024 * 1024, "5.1 GB")]
        public void Bytes_UsesBinaryUnits(ulong bytes, string expected)
        {
            Assert.Equal(expected, MachineStatsReport.Bytes(bytes));
        }
    }
}
