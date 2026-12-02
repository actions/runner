using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GitHub.Actions.RunService.WebApi;

namespace GitHub.Runner.Worker.MachineStats
{
    public static class MachineStatsReport
    {
        public const int SparklineColumns = 60;
        public const int StepNameWidth = 40;
        private const string SparkChars = "▁▂▃▄▅▆▇█";

        public static IReadOnlyList<string> Format(MachineStatsBuckets buckets, IEnumerable<StepResult> steps, int cpuCount, bool inContainer, bool hasIoWait)
        {
            var lines = new List<string>();
            if (buckets == null)
            {
                return lines;
            }

            var total = buckets.Total();
            if (total.Count == 0)
            {
                lines.Add("Machine stats: no samples collected");
                return lines;
            }

            bool showCores = !inContainer && cpuCount > 0;
            var headline = new StringBuilder("Machine stats: CPU avg ")
                .Append(Pct(total.CpuBusyAvg)).Append(" peak ").Append(Pct(total.CpuBusyMax));
            if (showCores)
            {
                headline.Append(Invariant($" of {cpuCount} CPUs"));
            }
            headline.Append(", memory peak ").Append(Bytes(total.MemUsedMax))
                .Append(" of ").Append(Bytes(total.MemTotalBytes))
                .Append(" (").Append(Pct(Ratio(total.MemUsedMax, total.MemTotalBytes))).Append(')');
            if (total.HasSwap)
            {
                headline.Append(", swap peak ").Append(Bytes(total.SwapUsedMax));
            }
            headline.Append(Invariant($", {total.Count} samples"));
            lines.Add(headline.ToString());

            lines.Add("##[group]Machine stats");
            lines.Add(inContainer
                ? "Scope: the runner is in a container; numbers are host-wide and may include other workloads"
                : "Scope: host-wide (all processes on this machine)");

            var columns = buckets.Columns(SparklineColumns);
            lines.Add("CPU     " + Sparkline(columns, c => c.CpuBusyMax));
            lines.Add("Memory  " + Sparkline(columns, c => Ratio(c.MemUsedMax, c.MemTotalBytes)));

            if (hasIoWait)
            {
                lines.Add($"CPU iowait avg {Pct(total.CpuIoWaitAvg)} peak {Pct(total.CpuIoWaitMax)}, steal avg {Pct(total.CpuStealAvg)}");
            }

            if (total.PsiCount > 0)
            {
                lines.Add($"Pressure (share of time some tasks stalled): cpu avg {Pct(total.PsiCpuAvg)} peak {Pct(total.PsiCpuMax)}, " +
                          $"memory avg {Pct(total.PsiMemAvg)} peak {Pct(total.PsiMemMax)}, io avg {Pct(total.PsiIoAvg)} peak {Pct(total.PsiIoMax)}");
            }

            var timedSteps = (steps ?? Enumerable.Empty<StepResult>())
                .Where(s => s?.StartedAt != null && s.CompletedAt != null)
                .OrderBy(s => s.StartedAt.Value)
                .ThenBy(s => s.Number ?? int.MaxValue)
                .ToList();
            if (timedSteps.Count > 0)
            {
                string coresNote = showCores ? Invariant($" (of {cpuCount} CPUs)") : string.Empty;
                lines.Add(StepRow("Step", "Duration", "CPU avg" + coresNote, "CPU peak", "Memory peak", hasIoWait ? "IO wait avg" : null));
                foreach (var step in timedSteps)
                {
                    var window = buckets.Window(step.StartedAt.Value, step.CompletedAt.Value);
                    string duration = Duration(step.CompletedAt.Value - step.StartedAt.Value);
                    if (window.Count == 0)
                    {
                        lines.Add(StepRow(StepName(step.Name), duration, "-", "-", "-", hasIoWait ? "-" : null));
                        continue;
                    }

                    lines.Add(StepRow(
                        StepName(step.Name),
                        duration,
                        Cpu(window.CpuBusyAvg, showCores ? cpuCount : 0),
                        Cpu(window.CpuBusyMax, showCores ? cpuCount : 0),
                        Bytes(window.MemUsedMax),
                        hasIoWait ? Pct(window.CpuIoWaitAvg) : null));
                }
            }

            lines.Add("##[endgroup]");
            return lines;
        }

        internal static string Sparkline(MachineStatsAggregate[] columns, Func<MachineStatsAggregate, double> pct)
        {
            var sb = new StringBuilder(columns.Length);
            foreach (var column in columns)
            {
                int level = (int)Math.Round(Math.Clamp(pct(column), 0, 100) / 100 * (SparkChars.Length - 1));
                sb.Append(SparkChars[level]);
            }
            return sb.ToString();
        }

        internal static string Bytes(ulong bytes)
        {
            const double KB = 1024, MB = KB * 1024, GB = MB * 1024;
            return bytes switch
            {
                >= (ulong)GB => Invariant($"{bytes / GB:F1} GB"),
                >= (ulong)MB => Invariant($"{bytes / MB:F0} MB"),
                >= (ulong)KB => Invariant($"{bytes / KB:F0} KB"),
                _ => Invariant($"{bytes} B"),
            };
        }

        internal static string Duration(TimeSpan d)
        {
            if (d < TimeSpan.Zero)
            {
                d = TimeSpan.Zero;
            }
            if (d.TotalSeconds < 60)
            {
                return Invariant($"{(int)d.TotalSeconds}s");
            }
            if (d.TotalMinutes < 60)
            {
                return Invariant($"{(int)d.TotalMinutes}m {d.Seconds:D2}s");
            }
            return Invariant($"{(int)d.TotalHours}h {d.Minutes:D2}m");
        }

        private static string StepName(string name)
        {
            var sb = new StringBuilder(name ?? string.Empty);
            for (int i = 0; i < sb.Length; i++)
            {
                if (char.IsControl(sb[i]))
                {
                    sb[i] = ' ';
                }
            }
            string clean = sb.ToString().Trim();
            return clean.Length <= StepNameWidth ? clean : clean.Substring(0, StepNameWidth - 1) + "…";
        }

        // Rows are indented so a step name can never start a line with a log command such as ##[group].
        private static string StepRow(string name, string duration, string cpuAvg, string cpuPeak, string memPeak, string ioWait)
        {
            string row = Invariant($"  {name,-StepNameWidth}  {duration,-8}  {cpuAvg,-22}  {cpuPeak,-17}  {memPeak,-11}");
            return (ioWait == null ? row : row + "  " + ioWait).TrimEnd();
        }

        private static string Cpu(double pct, int cpuCount)
        {
            return cpuCount > 0
                ? Invariant($"{Pct(pct)} ({pct / 100 * cpuCount:F1} CPUs)")
                : Pct(pct);
        }

        private static string Pct(double pct) => Invariant($"{pct:F0}%");

        private static double Ratio(ulong part, ulong whole) => whole == 0 ? 0 : 100.0 * part / whole;

        private static string Invariant(FormattableString s) => FormattableString.Invariant(s);
    }
}
