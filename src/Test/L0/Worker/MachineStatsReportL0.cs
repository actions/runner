using System;
using System.Collections.Generic;
using System.Linq;
using GitHub.Actions.RunService.WebApi;
using GitHub.DistributedTask.Logging;
using GitHub.Runner.Worker.MachineStats;
using Xunit;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class MachineStatsReportL0
    {
        private const ulong GB = 1024UL * 1024 * 1024;
        private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly ISecretMasker NoSecrets = new SecretMasker();

        private static MachineSample Sample(int second, double cpu, ulong memUsed, double ioWait = 0, double? psiCpu = null, ulong? swap = 0, double seconds = 1)
        {
            return new MachineSample
            {
                StartUtc = T0.AddSeconds(second),
                EndUtc = T0.AddSeconds(second + seconds),
                MemoryUtc = T0.AddSeconds(second + seconds),
                Seconds = seconds,
                CpuTotalTicks = 100 * seconds,
                CpuBusyTicks = cpu * seconds,
                CpuIoWaitTicks = ioWait * seconds,
                MemTotalBytes = 16 * GB,
                MemUsedBytes = memUsed,
                SwapUsedBytes = swap,
                PsiCpuPct = psiCpu,
                PsiMemPct = psiCpu.HasValue ? 0 : null,
                PsiIoPct = psiCpu.HasValue ? 0 : null,
            };
        }

        private static MachineStatsBuckets TwoPhaseJob(double? psiCpu = null, int cpuCount = 4, bool cpuIsProcessorGroup = false, bool usesLinuxProcView = false)
        {
            var buckets = new MachineStatsBuckets
            {
                CpuCount = cpuCount,
                CpuIsProcessorGroup = cpuIsProcessorGroup,
                UsesLinuxProcView = usesLinuxProcView,
            };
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
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, inContainer: false, hasIoWait: false);

            Assert.Equal("CPU avg 50% peak 90% of 4 CPUs, memory peak 8.0 GB of 16.0 GB (50%), swap peak 0 B, 20 samples", lines[0]);
            Assert.Equal("Scope: host-wide (all processes on this machine)", lines[1]);
            Assert.DoesNotContain(lines, l => l.StartsWith("##["));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void MemoryOnlySnapshotsAreReportedWithoutCpuSamples()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 4 };
            var snapshot = new MachineSample
            {
                StartUtc = T0,
                EndUtc = T0,
                MemoryUtc = T0,
                MemTotalBytes = 16 * GB,
                MemUsedBytes = 8 * GB,
                SwapUsedBytes = 2 * GB,
            };
            buckets.Add(in snapshot);

            var lines = MachineStatsReport.Format(buckets, new[] { Step(1, "Build", 0, 10) }, NoSecrets, false, false);

            Assert.StartsWith("CPU avg - peak - of 4 CPUs, memory peak 8.0 GB of 16.0 GB (50%), swap peak 2.0 GB, 0 samples", lines[0]);
            Assert.Contains(lines, l => l.StartsWith("  1  Build") && l.Contains("8.0 GB") && l.Contains("  -"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_EachGetTheirOwnWindowStats()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, inContainer: false, hasIoWait: true);

            string checkout = Assert.Single(lines, l => l.StartsWith("  1  Checkout"));
            string build = Assert.Single(lines, l => l.StartsWith("  2  Build"));
            Assert.Contains("10s", checkout);
            Assert.Contains("10% (0.4 CPUs)", checkout);
            Assert.Contains("2.0 GB", checkout);
            Assert.EndsWith("4%", checkout);
            Assert.Contains("90% (3.6 CPUs)", build);
            Assert.Contains("8.0 GB", build);
            Assert.EndsWith("0%", build);
            Assert.Contains(lines, l => l.StartsWith("  #  Step") && l.Contains("(of 4 CPUs)") && l.Contains("IO wait avg"));
            Assert.Contains("CPU iowait avg 2% peak 4%, steal avg 0%", lines);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_SkippedStepsHaveNoRowsOrMarkers()
        {
            var steps = new[]
            {
                new StepResult
                {
                    Number = 1,
                    Name = "Skipped setup",
                    StartedAt = T0,
                    CompletedAt = T0.AddSeconds(5),
                    Conclusion = GitHub.DistributedTask.WebApi.TaskResult.Skipped,
                },
                Step(2, "Build", 5, 10),
            };

            var lines = MachineStatsReport.Format(TwoPhaseJob(), steps, NoSecrets, false, false);

            Assert.DoesNotContain(lines, l => l.Contains("Skipped setup"));
            Assert.Contains(lines, l => l.StartsWith("  1  Build"));
            Assert.Contains("Steps " + new string(' ', 15) + "1", lines);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_DrawTheShapeOfTheJobOnAFixedScale()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, inContainer: false, hasIoWait: false).ToList();

            int cpu = lines.IndexOf("CPU busy, % of 4 CPUs (peak per column)");
            Assert.True(cpu > 0);
            Assert.Equal("100% ┤" + new string(' ', 30) + new string('▂', 30), lines[cpu + 1]);
            Assert.Equal(" 50% ┤" + new string(' ', 30) + new string('█', 30), lines[cpu + 5]);
            Assert.Equal("     │" + new string('▆', 30) + new string('█', 30), lines[cpu + 8]);
            Assert.Equal("  0% └┬" + new string('─', 29) + "┬" + new string('─', 28) + "┬", lines[cpu + 9]);

            int memory = lines.IndexOf("Memory used, % of 16.0 GB (peak per column)");
            Assert.True(memory > cpu);
            Assert.Equal(" 50% ┤" + new string(' ', 30) + new string('█', 30), lines[memory + 5]);
            Assert.Equal("     │" + new string(' ', 30) + new string('█', 30), lines[memory + 6]);
            Assert.Equal("     │" + new string('█', 60), lines[memory + 8]);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_TimeAxisAndStepMarkersLineUpWithTheSteps()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, inContainer: false, hasIoWait: false).ToList();

            string timeLabels = "      0s" + new string(' ', 27) + "10s" + new string(' ', 25) + "20s";
            string stepMarkers = "Steps 1" + new string(' ', 29) + "2";
            Assert.Equal(2, lines.Count(l => l == timeLabels));
            Assert.Equal(2, lines.Count(l => l == stepMarkers));
            Assert.Equal(lines.IndexOf(timeLabels) + 1, lines.IndexOf(stepMarkers));
            Assert.Contains(lines, l => l.StartsWith("  1  Checkout"));
            Assert.Contains(lines, l => l.StartsWith("  2  Build"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_UnevenIntervalsKeepPeaksBesideTheCorrectStep()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 4 };
            buckets.Add(Sample(0, 100, 16 * GB));
            buckets.Add(Sample(1, 0, 0, seconds: 10));
            var steps = new[] { Step(1, "Short busy step", 0, 1), Step(2, "Long idle step", 1, 11) };

            var lines = MachineStatsReport.Format(buckets, steps, NoSecrets, false, false).ToList();

            int cpu = lines.IndexOf("CPU busy, % of 4 CPUs (peak per column)");
            int memory = lines.IndexOf("Memory used, % of 16.0 GB (peak per column)");
            Assert.Equal("100% ┤" + new string('█', 6), lines[cpu + 1]);
            Assert.Equal("100% ┤" + new string('█', 6), lines[memory + 1]);
            Assert.Equal(2, lines.Count(l => l == "Steps 1    2"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_StepsThatStartTogetherKeepTheirOrderAndLongJobsStayInWidth()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 2 };
            for (int i = 0; i < 5000; i++)
            {
                buckets.Add(Sample(i, i % 100, 4 * GB));
            }
            var steps = Enumerable.Range(1, 40).Select(n => Step(n, "step " + n, 0, 1)).ToArray();

            var lines = MachineStatsReport.Format(buckets, steps, NoSecrets, inContainer: false, hasIoWait: false);

            Assert.Contains("Steps 1", lines);
            Assert.Contains("      Z", lines);
            Assert.Contains(lines, l => l.StartsWith("  Z  step 35"));
            Assert.Contains(lines, l => l.StartsWith("     step 36"));
            Assert.All(lines.Where(l => l.Contains('┤') || l.Contains('│') || l.Contains('└')), l => Assert.True(l.Length <= 6 + MachineStatsReport.ChartColumns, l));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_CollidingStepMarkersKeepTheirTimestampColumn()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 2 };
            buckets.Add(Sample(0, 0, GB));
            buckets.Add(Sample(3599, 0, GB));
            var steps = Enumerable.Range(1, 15)
                .Select(n => Step(n, "setup " + n, n - 1, n))
                .Append(Step(16, "Build", 15, 20))
                .ToArray();

            var lines = MachineStatsReport.Format(buckets, steps, NoSecrets, false, false);
            var markers = "123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            var markerStarts = lines.Select((line, index) => (line, index))
                .Where(x => x.line.StartsWith("Steps "))
                .Select(x => x.index)
                .ToArray();

            Assert.Equal(2, markerStarts.Length);
            foreach (int start in markerStarts)
            {
                Assert.Equal("Steps 1", lines[start]);
                for (int i = 1; i < 16; i++)
                {
                    Assert.Equal("      " + markers[i], lines[start + i]);
                }
            }
            Assert.Contains(lines, l => l.StartsWith("  G  Build"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_StepsThatStartAtTheEndStillGetAMarker()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 2 };
            for (int i = 0; i < 60; i++)
            {
                buckets.Add(Sample(i, 50, 4 * GB));
            }
            var steps = new[]
            {
                Step(1, "Build", 0, 59),
                Step(2, "Upload", 59, 60),
                Step(3, "Post checkout", 59, 60),
                Step(4, "Cleanup", 59, 60),
            };

            var lines = MachineStatsReport.Format(buckets, steps, NoSecrets, inContainer: false, hasIoWait: false);

            Assert.Contains("Steps 1" + new string(' ', MachineStatsReport.ChartColumns - 2) + "2", lines);
            Assert.Contains(new string(' ', MachineStatsReport.ChartColumns + 5) + "3", lines);
            Assert.Contains(new string(' ', MachineStatsReport.ChartColumns + 5) + "4", lines);
            Assert.Contains(lines, l => l.StartsWith("  4  Cleanup"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_MemoryPeakUsesItsObservationTime()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 4 };
            buckets.Add(Sample(10, 10, 3 * GB));
            buckets.Add(Sample(11, 20, 8 * GB));
            var steps = new[]
            {
                Step(1, "First step", 10, 10),
                Step(2, "Second step", 10, 12),
            };
            steps[0].CompletedAt = T0.AddMilliseconds(10_200);
            steps[1].StartedAt = T0.AddMilliseconds(10_200);

            var lines = MachineStatsReport.Format(buckets, steps, NoSecrets, false, false);

            Assert.Contains(lines, l => l.StartsWith("  1  First step") && l.Contains("10%") && l.Contains("  -"));
            Assert.Contains(lines, l => l.StartsWith("  2  Second step") && l.Contains("3.0 GB"));
            Assert.DoesNotContain(lines, l => l.StartsWith("  1  First step") && l.Contains("8.0 GB"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void StepsAfterSamplingStopsStayInTheTableWithoutChartMarkers()
        {
            var steps = new[]
            {
                Step(1, "Build", 0, 10),
                Step(2, "Upload", 10, 20),
                Step(3, "After sampling", 21, 22),
            };

            var lines = MachineStatsReport.Format(TwoPhaseJob(), steps, NoSecrets, false, false);

            Assert.DoesNotContain(lines.Where(line => line.StartsWith("Steps ")), line => line.Contains('3'));
            Assert.Contains(lines, line => line.StartsWith("  3  After sampling") && line.Contains("  -"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Container_UsesTheRunnerVisibleOsViewAndKeepsTheCpuCount()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, inContainer: true, hasIoWait: false);

            Assert.StartsWith("CPU avg 50% peak 90% of 4 CPUs, memory peak", lines[0]);
            Assert.Contains("Scope: the runner is in a container; metrics use the OS view visible to the runner; numbers may include other workloads", lines);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void LinuxProcScopeDoesNotClaimHostWideMetrics()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(usesLinuxProcView: true), TwoSteps, NoSecrets, true, false);

            Assert.Contains("Scope: Linux counters use the /proc view visible to the runner; numbers may include other workloads", lines);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void UnknownCpuCount_DropsCpuConversions()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(cpuCount: 0), TwoSteps, NoSecrets, inContainer: false, hasIoWait: false);

            Assert.StartsWith("CPU avg 50% peak 90%, memory peak", lines[0]);
            Assert.Contains("CPU busy, % (peak per column)", lines);
            Assert.Contains(lines, l => l.StartsWith("  2  Build") && l.Contains("90%"));
            Assert.DoesNotContain(lines, l => l.Contains("CPUs"));
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        [InlineData(false, 8)]
        [InlineData(true, 8)]
        [InlineData(false, 0)]
        public void ProcessorGroup_DoesNotClaimHostWideCpu(bool inContainer, int cpuCount)
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(cpuCount: cpuCount, cpuIsProcessorGroup: true), TwoSteps, NoSecrets, inContainer, false);

            Assert.Equal("Scope: CPU covers the sampler thread's processor group; memory is host-wide; numbers may include other workloads", lines[1]);
            if (cpuCount > 0)
            {
                Assert.StartsWith("CPU avg 50% peak 90% of 8 CPUs", lines[0]);
                Assert.Contains(lines, l => l.StartsWith("  2  Build") && l.Contains("90% (7.2 CPUs)"));
            }
            else
            {
                Assert.DoesNotContain(lines, l => l.Contains("CPUs"));
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_LongJobsSayHowCoarseTheStepNumbersAre()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 2 };
            for (int i = 0; i < 3000; i++)
            {
                buckets.Add(Sample(i, 50, 4 * GB));
            }

            var longJob = MachineStatsReport.Format(buckets, new[] { Step(1, "Build", 0, 3000) }, NoSecrets, inContainer: false, hasIoWait: false);
            var shortJob = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, inContainer: false, hasIoWait: false);

            Assert.Equal(4, buckets.SamplesPerBucket);
            Assert.Contains("Step resolution: 4s; a short step also includes data from the steps around it", longJob);
            Assert.Equal(longJob.ToList().IndexOf("Step resolution: 4s; a short step also includes data from the steps around it") + 1, longJob.ToList().FindIndex(l => l.StartsWith("  #  Step")));
            Assert.DoesNotContain(shortJob, l => l.StartsWith("Step resolution"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Pressure_ShownOnlyWhenAvailable()
        {
            var withPsi = MachineStatsReport.Format(TwoPhaseJob(psiCpu: 12), TwoSteps, NoSecrets, false, true);
            var withoutPsi = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, NoSecrets, false, true);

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

            var lines = MachineStatsReport.Format(TwoPhaseJob(), steps, NoSecrets, false, false);

            Assert.DoesNotContain(lines, l => l.Contains("never ran"));
            Assert.DoesNotContain(lines, l => l.StartsWith("##["));
            string longName = Assert.Single(lines, l => l.Contains("##[group]xxx"));
            Assert.Contains("…", longName);
            Assert.Contains(lines, l => l.Contains("line one line two"));
            Assert.Contains(lines, l => l.Contains("after the job") && l.Contains("-"));
            Assert.DoesNotContain(lines, l => l.Contains('\n'));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_NamesNeverBreakTheRowOrSplitACharacter()
        {
            var steps = new[]
            {
                Step(1, "one\u2028two\u2029three\u0085four", 0, 10),
                Step(2, new string('x', MachineStatsReport.StepNameWidth - 2) + "\U0001F600tail", 10, 20),
            };

            var lines = MachineStatsReport.Format(TwoPhaseJob(), steps, NoSecrets, false, false);

            Assert.Contains(lines, l => l.StartsWith("  1  one two three four"));
            Assert.Contains(lines, l => l.StartsWith("  2  " + new string('x', MachineStatsReport.StepNameWidth - 2) + "…"));
            Assert.DoesNotContain(lines, l => l.Any(c => char.IsSurrogate(c) || c is '\u2028' or '\u2029' or '\u0085'));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Steps_NamesAreMaskedBeforeTheyAreCleanedOrCut()
        {
            var masker = new SecretMasker();
            masker.AddValue("hunter2-crosses-the-cut");
            masker.AddValue("tab\tsecret");
            string prefix = new string('x', MachineStatsReport.StepNameWidth - 10);
            var steps = new[]
            {
                Step(1, "use tab\tsecret here", 0, 10),
                Step(2, prefix + "hunter2-crosses-the-cut", 10, 20),
            };

            var lines = MachineStatsReport.Format(TwoPhaseJob(), steps, masker, false, false);

            Assert.Contains(lines, l => l.StartsWith("  1  use *** here"));
            Assert.Contains(lines, l => l.StartsWith("  2  " + prefix + "***"));
            Assert.DoesNotContain(lines, l => l.Contains("hunter") || l.Contains("tab secret"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void NoSamplesOrNullBuckets_GiveNothing()
        {
            Assert.Empty(MachineStatsReport.Format(new MachineStatsBuckets { CpuCount = 4 }, null, NoSecrets, false, false));
            Assert.Empty(MachineStatsReport.Format(null, TwoSteps, NoSecrets, false, false));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void NoSwapOnTheOs_OmitsSwap()
        {
            var buckets = new MachineStatsBuckets { CpuCount = 2 };
            buckets.Add(Sample(0, 50, 4 * GB, swap: null));

            var lines = MachineStatsReport.Format(buckets, Array.Empty<StepResult>(), NoSecrets, false, false);

            Assert.DoesNotContain("swap", lines[0]);
            Assert.DoesNotContain(lines, l => l.StartsWith("Steps") || l.Contains("Duration"));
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
