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
        public void Charts_DrawTheShapeOfTheJobOnAFixedScale()
        {
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, cpuCount: 4, inContainer: false, hasIoWait: false).ToList();

            // 20 samples stretch to 60 columns. 10% is 6 of 64 levels; 90% is 58 (7 full rows and a 2/8 block).
            int cpu = lines.IndexOf("CPU busy, % of 4 CPUs, peak 90%");
            Assert.True(cpu > 0);
            Assert.Equal("100% ┤" + new string(' ', 30) + new string('▂', 30), lines[cpu + 1]);
            Assert.Equal(" 50% ┤" + new string(' ', 30) + new string('█', 30), lines[cpu + 5]);
            Assert.Equal("     │" + new string('▆', 30) + new string('█', 30), lines[cpu + 8]);
            Assert.Equal("  0% └┬" + new string('─', 29) + "┬" + new string('─', 28) + "┬", lines[cpu + 9]);

            // 2 GB and 8 GB of 16 GB are 12.5% (8 levels, one full row) and 50% (32 levels, four full rows).
            int memory = lines.IndexOf("Memory used, % of 16.0 GB, peak 8.0 GB (50%)");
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
            var lines = MachineStatsReport.Format(TwoPhaseJob(), TwoSteps, cpuCount: 4, inContainer: false, hasIoWait: false).ToList();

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
        public void Charts_StepsThatStartTogetherKeepTheirOrderAndLongJobsStayInWidth()
        {
            var buckets = new MachineStatsBuckets();
            for (int i = 0; i < 5000; i++)
            {
                buckets.Add(Sample(i, i % 100, 4 * GB));
            }
            var steps = Enumerable.Range(1, 40).Select(n => Step(n, "step " + n, 0, 1)).ToArray();

            var lines = MachineStatsReport.Format(buckets, steps, cpuCount: 2, inContainer: false, hasIoWait: false);

            Assert.Contains("Steps 123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ", lines);
            Assert.Contains(lines, l => l.StartsWith("  Z  step 35"));
            Assert.Contains(lines, l => l.StartsWith("     step 36"));
            Assert.All(lines.Where(l => l.Contains('┤') || l.Contains('│') || l.Contains('└')), l => Assert.True(l.Length <= 6 + MachineStatsReport.ChartColumns, l));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Charts_StepsThatStartAtTheEndStillGetAMarker()
        {
            var buckets = new MachineStatsBuckets();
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

            var lines = MachineStatsReport.Format(buckets, steps, cpuCount: 2, inContainer: false, hasIoWait: false);

            Assert.Contains("Steps 1" + new string(' ', MachineStatsReport.ChartColumns - 4) + "234", lines);
            Assert.Contains(lines, l => l.StartsWith("  4  Cleanup"));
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
            Assert.DoesNotContain(lines, l => l.StartsWith("Steps") || l.Contains("Duration"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Markdown_ShowsTheHeadlineChartsAndNotesFromTheLog()
        {
            var log = MachineStatsReport.Format(TwoPhaseJob(psiCpu: 12), TwoSteps, 4, false, true).ToList();
            string summary = MachineStatsReport.FormatMarkdown(TwoPhaseJob(psiCpu: 12), TwoSteps, 4, false, true);
            var md = summary.Split('\n').ToList();

            Assert.Equal("### Machine stats", md[0]);
            Assert.Equal("CPU avg 50% peak 90% of 4 CPUs, memory peak 8.0 GB of 16.0 GB (50%), swap peak 0 B, 20 samples", md[2]);
            Assert.Equal("Scope: host-wide (all processes on this machine)", md[4]);

            int open = md.IndexOf("```text");
            int close = md.IndexOf("```", open + 1);
            var fenced = md.GetRange(open + 1, close - open - 1);
            int logCpu = log.IndexOf("CPU busy, % of 4 CPUs, peak 90%");
            Assert.Equal("CPU busy, % of 4 CPUs, peak 90%", fenced[0]);
            Assert.Contains("Memory used, % of 16.0 GB, peak 8.0 GB (50%)", fenced);
            Assert.Equal(log.GetRange(logCpu, fenced.Count), fenced);
            Assert.Equal(string.Empty, log[logCpu + fenced.Count]);

            Assert.Equal(new[] { string.Empty, "CPU iowait avg 2% peak 4%, steal avg 0%", string.Empty }, md.GetRange(close + 1, 3));
            Assert.Equal("Pressure (share of time some tasks stalled): cpu avg 12% peak 12%, memory avg 0% peak 0%, io avg 0% peak 0%", md[close + 4]);
            Assert.DoesNotContain(md, l => l.StartsWith("##["));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Markdown_StepTableEscapesStepNames()
        {
            var steps = new[]
            {
                Step(1, "Checkout", 0, 10),
                Step(2, "Build | <img src=x> [x](http://e) *y*", 10, 20),
                Step(3, "after the job", 100, 101),
            };

            var md = MachineStatsReport.FormatMarkdown(TwoPhaseJob(), steps, 4, false, true).Split('\n');

            int header = Array.IndexOf(md, "| # | Step | Duration | CPU avg (of 4 CPUs) | CPU peak | Memory peak | IO wait avg |");
            Assert.True(header > 0);
            Assert.Equal(string.Empty, md[header - 1]);
            Assert.Equal(new[]
            {
                "| --- | --- | ---: | ---: | ---: | ---: | ---: |",
                "| 1 | Checkout | 10s | 10% (0.4 CPUs) | 10% (0.4 CPUs) | 2.0 GB | 4% |",
                @"| 2 | Build \| \<img src\=x\> \[x\]\(http\:\/\/e\) \*y\* | 10s | 90% (3.6 CPUs) | 90% (3.6 CPUs) | 8.0 GB | 0% |",
                "| 3 | after the job | 1s | - | - | - | - |",
                string.Empty,
            }, md[(header + 1)..]);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Markdown_TableOnlyForTimedStepsAndIoWaitColumnOnlyWhenMeasured()
        {
            string noSteps = MachineStatsReport.FormatMarkdown(TwoPhaseJob(), null, 4, true, false);
            string noIoWait = MachineStatsReport.FormatMarkdown(TwoPhaseJob(), TwoSteps, 4, true, false);

            Assert.DoesNotContain("| # |", noSteps);
            Assert.EndsWith("```\n", noSteps);
            Assert.Contains("\n| # | Step | Duration | CPU avg | CPU peak | Memory peak |\n| --- | --- | ---: | ---: | ---: | ---: |\n", noIoWait);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void Markdown_NothingToReportGivesNoSummary()
        {
            Assert.Null(MachineStatsReport.FormatMarkdown(null, TwoSteps, 4, false, false));
            Assert.Null(MachineStatsReport.FormatMarkdown(new MachineStatsBuckets(), TwoSteps, 4, false, false));
        }

        [Theory]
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
