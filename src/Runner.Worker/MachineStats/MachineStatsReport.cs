using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GitHub.Actions.RunService.WebApi;
using GitHub.DistributedTask.Logging;

namespace GitHub.Runner.Worker.MachineStats
{
    internal static class MachineStatsReport
    {
        public const int ChartColumns = 60;
        public const int ChartRows = 8;
        public const int StepNameWidth = 40;
        private const string PartialBlocks = "▁▂▃▄▅▆▇";
        private const string StepMarkers = "123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        private const string AxisPad = "      ";

        public static IReadOnlyList<string> Format(MachineStatsBuckets buckets, IEnumerable<StepResult> steps, ISecretMasker secretMasker, bool inContainer, bool hasIoWait)
        {
            var lines = new List<string>();
            if (buckets == null)
            {
                return lines;
            }

            var total = buckets.Total();
            if (total.MemoryCount == 0)
            {
                return lines;
            }

            int cpuCount = buckets.CpuCount;
            bool showCores = cpuCount > 0;
            var headline = total.Count > 0
                ? new StringBuilder("CPU avg ").Append(Pct(total.CpuBusyAvg)).Append(" peak ").Append(Pct(total.CpuBusyMax))
                : new StringBuilder("CPU avg - peak -");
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
            lines.Add(buckets.CpuIsProcessorGroup
                ? "Scope: CPU covers the sampler thread's processor group; memory is host-wide; numbers may include other workloads"
                : buckets.UsesLinuxProcView
                    ? "Scope: Linux counters use the /proc view visible to the runner; numbers may include other workloads"
                : inContainer
                    ? "Scope: the runner is in a container; metrics use the OS view visible to the runner; numbers may include other workloads"
                    : "Scope: host-wide (all processes on this machine)");

            var timedSteps = (steps ?? Enumerable.Empty<StepResult>())
                .Where(s => s?.StartedAt != null && s.CompletedAt != null && s.Conclusion != GitHub.DistributedTask.WebApi.TaskResult.Skipped)
                .OrderBy(s => s.StartedAt.Value)
                .ThenBy(s => s.Number ?? int.MaxValue)
                .ToList();
            var columns = buckets.Columns(ChartColumns);
            var chartSteps = timedSteps.Where(s => s.StartedAt.Value <= total.LastUtc).ToList();
            var footer = TimeAxis(total.FirstUtc, total.LastUtc, chartSteps);

            lines.Add(string.Empty);
            lines.Add((showCores ? Invariant($"CPU busy, % of {cpuCount} CPUs") : "CPU busy, %") + " (peak per column)");
            lines.AddRange(Chart(columns, c => c.CpuBusyMax));
            lines.AddRange(footer);

            lines.Add(string.Empty);
            lines.Add("Memory used, % of " + Bytes(total.MemTotalBytes) + " (peak per column)");
            lines.AddRange(Chart(columns, c => Ratio(c.MemUsedMax, c.MemTotalBytes)));
            lines.AddRange(footer);
            lines.Add(string.Empty);

            if (hasIoWait && total.Count > 0)
            {
                lines.Add($"CPU iowait avg {Pct(total.CpuIoWaitAvg)} peak {Pct(total.CpuIoWaitMax)}, steal avg {Pct(total.CpuStealAvg)}");
            }

            if (total.HasPsi)
            {
                lines.Add($"Pressure (share of time some tasks stalled): cpu avg {Pct(total.PsiCpuAvg)} peak {Pct(total.PsiCpuMax)}, " +
                          $"memory avg {Pct(total.PsiMemAvg)} peak {Pct(total.PsiMemMax)}, io avg {Pct(total.PsiIoAvg)} peak {Pct(total.PsiIoMax)}");
            }

            if (timedSteps.Count > 0)
            {
                if (buckets.SamplesPerBucket > 1 && total.MemoryCount > 1)
                {
                    var spanTicks = (total.LastUtc - total.FirstUtc).Ticks;
                    var intervalCount = total.MemoryCount - 1;
                    var resolution = TimeSpan.FromTicks((long)((double)spanTicks * buckets.SamplesPerBucket / intervalCount));
                    lines.Add($"Step resolution: {Duration(resolution)}; a short step also includes data from the steps around it");
                }

                string coresNote = showCores ? Invariant($" (of {cpuCount} CPUs)") : string.Empty;
                lines.Add(StepRow("#", "Step", "Duration", "CPU avg" + coresNote, "CPU peak", "Memory peak", hasIoWait ? "IO wait avg" : null));
                for (int i = 0; i < timedSteps.Count; i++)
                {
                    var step = timedSteps[i];
                    string marker = Marker(i)?.ToString() ?? string.Empty;
                    string name = StepName(secretMasker.MaskSecrets(step.Name));
                    var window = buckets.Window(step.StartedAt.Value, step.CompletedAt.Value);
                    string duration = Duration(step.CompletedAt.Value - step.StartedAt.Value);
                    if (window.Count == 0 && window.MemoryCount == 0)
                    {
                        lines.Add(StepRow(marker, name, duration, "-", "-", "-", hasIoWait ? "-" : null));
                        continue;
                    }

                    lines.Add(StepRow(
                        marker,
                        name,
                        duration,
                        window.Count > 0 ? Cpu(window.CpuBusyAvg, cpuCount) : "-",
                        window.Count > 0 ? Cpu(window.CpuBusyMax, cpuCount) : "-",
                        window.MemoryCount > 0 ? Bytes(window.MemUsedMax) : "-",
                        hasIoWait ? (window.Count > 0 ? Pct(window.CpuIoWaitAvg) : "-") : null));
                }
            }

            return lines;
        }

        private static List<string> Chart(MachineStatsAggregate[] columns, Func<MachineStatsAggregate, double> pct)
        {
            var eighths = new int[ChartColumns];
            for (int x = 0; x < ChartColumns; x++)
            {
                var column = columns[x];
                eighths[x] = (int)Math.Round(Math.Clamp(pct(column), 0, 100) / 100 * ChartRows * 8);
            }

            var rows = new List<string>(ChartRows + 1);
            for (int row = ChartRows - 1; row >= 0; row--)
            {
                string label = row == ChartRows - 1 ? "100% ┤" : row == ChartRows / 2 - 1 ? " 50% ┤" : "     │";
                var sb = new StringBuilder(label, AxisPad.Length + ChartColumns);
                for (int x = 0; x < ChartColumns; x++)
                {
                    int fill = Math.Clamp(eighths[x] - row * 8, 0, 8);
                    sb.Append(fill == 0 ? ' ' : fill == 8 ? '█' : PartialBlocks[fill - 1]);
                }
                rows.Add(sb.ToString().TrimEnd());
            }

            var axis = new StringBuilder("  0% └").Append('─', ChartColumns);
            axis[AxisPad.Length] = '┬';
            axis[AxisPad.Length + ChartColumns / 2] = '┬';
            axis[AxisPad.Length + ChartColumns - 1] = '┬';
            rows.Add(axis.ToString());
            return rows;
        }

        private static List<string> TimeAxis(DateTime firstUtc, DateTime lastUtc, IReadOnlyList<StepResult> timedSteps)
        {
            var span = lastUtc - firstUtc;
            var labels = new char[ChartColumns];
            Array.Fill(labels, ' ');
            Place(labels, Duration(TimeSpan.Zero), 0);
            string middle = Duration(span / 2);
            Place(labels, middle, ChartColumns / 2 - middle.Length / 2);
            string end = Duration(span);
            Place(labels, end, ChartColumns - end.Length);

            var result = new List<string> { (AxisPad + new string(labels)).TrimEnd() };
            if (timedSteps.Count == 0)
            {
                return result;
            }

            int count = Math.Min(timedSteps.Count, StepMarkers.Length);
            var collisionCounts = new int[ChartColumns];
            var markerRows = new List<char[]>();
            for (int i = 0; i < count; i++)
            {
                int x = span <= TimeSpan.Zero
                    ? 0
                    : (int)Math.Clamp(Math.Floor((timedSteps[i].StartedAt.Value - firstUtc) / span * ChartColumns), 0, ChartColumns - 1);

                int row = collisionCounts[x]++;
                if (row == markerRows.Count)
                {
                    var markers = new char[ChartColumns];
                    Array.Fill(markers, ' ');
                    markerRows.Add(markers);
                }
                markerRows[row][x] = StepMarkers[i];
            }

            for (int row = 0; row < markerRows.Count; row++)
            {
                string prefix = row == 0 ? "Steps " : AxisPad;
                result.Add((prefix + new string(markerRows[row])).TrimEnd());
            }
            return result;
        }

        private static void Place(char[] buffer, string text, int start)
        {
            start = Math.Clamp(start, 0, Math.Max(0, buffer.Length - text.Length));
            for (int i = 0; i < text.Length && start + i < buffer.Length; i++)
            {
                buffer[start + i] = text[i];
            }
        }

        private static char? Marker(int stepIndex) => stepIndex < StepMarkers.Length ? StepMarkers[stepIndex] : null;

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
                if (char.IsControl(sb[i]) || char.GetUnicodeCategory(sb[i]) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                {
                    sb[i] = ' ';
                }
            }

            string clean = sb.ToString().Trim();
            if (clean.Length <= StepNameWidth)
            {
                return clean;
            }

            int cut = StepNameWidth - 1;
            if (char.IsHighSurrogate(clean[cut - 1]))
            {
                cut--;
            }
            return clean.Substring(0, cut) + "…";
        }

        private static string StepRow(string marker, string name, string duration, string cpuAvg, string cpuPeak, string memPeak, string ioWait)
        {
            string row = Invariant($"  {marker,-2} {name,-StepNameWidth}  {duration,-8}  {cpuAvg,-22}  {cpuPeak,-17}  {memPeak,-11}");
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
