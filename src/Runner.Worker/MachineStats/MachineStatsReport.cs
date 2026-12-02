using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GitHub.Actions.RunService.WebApi;

namespace GitHub.Runner.Worker.MachineStats
{
    public static class MachineStatsReport
    {
        public const int ChartColumns = 60;
        public const int ChartRows = 8;
        public const int StepNameWidth = 40;
        private const string PartialBlocks = "▁▂▃▄▅▆▇";
        private const string StepMarkers = "123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        private const string AxisPad = "      ";

        private sealed record StepRow(string Marker, string Name, string Duration, string CpuAvg, string CpuPeak, string MemPeak, string IoWait);

        private sealed record StepTable(StepRow Header, IReadOnlyList<StepRow> Rows);

        private sealed record Report(string Headline, string Scope, IReadOnlyList<string> Charts, IReadOnlyList<string> Notes, StepTable Steps);

        public static IReadOnlyList<string> Format(MachineStatsBuckets buckets, IEnumerable<StepResult> steps, int cpuCount, bool inContainer, bool hasIoWait)
        {
            var lines = new List<string>();
            if (buckets == null)
            {
                return lines;
            }

            var report = Build(buckets, steps, cpuCount, inContainer, hasIoWait);
            if (report == null)
            {
                lines.Add("Machine stats: no samples collected");
                return lines;
            }

            lines.Add("Machine stats: " + report.Headline);
            lines.Add("##[group]Machine stats");
            lines.Add(report.Scope);
            lines.Add(string.Empty);
            lines.AddRange(report.Charts);
            lines.Add(string.Empty);
            lines.AddRange(report.Notes);
            if (report.Steps != null)
            {
                lines.Add(LogRow(report.Steps.Header));
                lines.AddRange(report.Steps.Rows.Select(LogRow));
            }
            lines.Add("##[endgroup]");
            return lines;
        }

        // maskSecrets runs on each step name before Markdown escaping, because escaping a secret hides it from the masker.
        public static string FormatMarkdown(MachineStatsBuckets buckets, IEnumerable<StepResult> steps, int cpuCount, bool inContainer, bool hasIoWait, Func<string, string> maskSecrets = null)
        {
            var report = Build(buckets, steps, cpuCount, inContainer, hasIoWait);
            if (report == null)
            {
                return null;
            }

            var md = new StringBuilder("### Machine stats\n\n")
                .Append(report.Headline).Append("\n\n")
                .Append(report.Scope).Append("\n\n")
                .Append("```text\n");
            foreach (var line in report.Charts)
            {
                md.Append(line).Append('\n');
            }
            md.Append("```\n");
            foreach (var note in report.Notes)
            {
                md.Append('\n').Append(note).Append('\n');
            }
            if (report.Steps != null)
            {
                var header = MarkdownCells(report.Steps.Header);
                md.Append('\n').Append(MarkdownRow(header)).Append('\n')
                  .Append(MarkdownRow(header.Select((_, i) => i < 2 ? "---" : "---:"))).Append('\n');
                foreach (var row in report.Steps.Rows)
                {
                    md.Append(MarkdownRow(MarkdownCells(maskSecrets == null ? row : row with { Name = maskSecrets(row.Name) }))).Append('\n');
                }
            }
            return md.ToString();
        }

        // Null when there is nothing to report: no sampler output, or no samples in it.
        private static Report Build(MachineStatsBuckets buckets, IEnumerable<StepResult> steps, int cpuCount, bool inContainer, bool hasIoWait)
        {
            if (buckets == null)
            {
                return null;
            }

            var total = buckets.Total();
            if (total.Count == 0)
            {
                return null;
            }

            bool showCores = !inContainer && cpuCount > 0;
            var headline = new StringBuilder("CPU avg ")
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

            string scope = inContainer
                ? "Scope: the runner is in a container; numbers are host-wide and may include other workloads"
                : "Scope: host-wide (all processes on this machine)";

            var timedSteps = (steps ?? Enumerable.Empty<StepResult>())
                .Where(s => s?.StartedAt != null && s.CompletedAt != null)
                .OrderBy(s => s.StartedAt.Value)
                .ThenBy(s => s.Number ?? int.MaxValue)
                .ToList();
            var columns = buckets.Columns(ChartColumns);
            var footer = TimeAxis(total.FirstUtc, total.LastUtc, timedSteps);

            var charts = new List<string>();
            charts.Add((showCores ? Invariant($"CPU busy, % of {cpuCount} CPUs") : "CPU busy, %") + ", peak " + Pct(total.CpuBusyMax));
            charts.AddRange(Chart(columns, c => c.CpuBusyMax));
            charts.AddRange(footer);
            charts.Add(string.Empty);
            charts.Add("Memory used, % of " + Bytes(total.MemTotalBytes) + ", peak " + Bytes(total.MemUsedMax)
                + " (" + Pct(Ratio(total.MemUsedMax, total.MemTotalBytes)) + ")");
            charts.AddRange(Chart(columns, c => Ratio(c.MemUsedMax, c.MemTotalBytes)));
            charts.AddRange(footer);

            var notes = new List<string>();
            if (hasIoWait)
            {
                notes.Add($"CPU iowait avg {Pct(total.CpuIoWaitAvg)} peak {Pct(total.CpuIoWaitMax)}, steal avg {Pct(total.CpuStealAvg)}");
            }

            if (total.PsiCount > 0)
            {
                notes.Add($"Pressure (share of time some tasks stalled): cpu avg {Pct(total.PsiCpuAvg)} peak {Pct(total.PsiCpuMax)}, " +
                          $"memory avg {Pct(total.PsiMemAvg)} peak {Pct(total.PsiMemMax)}, io avg {Pct(total.PsiIoAvg)} peak {Pct(total.PsiIoMax)}");
            }

            StepTable table = null;
            if (timedSteps.Count > 0)
            {
                int cores = showCores ? cpuCount : 0;
                string coresNote = showCores ? Invariant($" (of {cpuCount} CPUs)") : string.Empty;
                var rows = new List<StepRow>(timedSteps.Count);
                for (int i = 0; i < timedSteps.Count; i++)
                {
                    var step = timedSteps[i];
                    string marker = Marker(i)?.ToString() ?? string.Empty;
                    string name = StepName(step.Name);
                    string duration = Duration(step.CompletedAt.Value - step.StartedAt.Value);
                    var window = buckets.Window(step.StartedAt.Value, step.CompletedAt.Value);
                    rows.Add(window.Count == 0
                        ? new StepRow(marker, name, duration, "-", "-", "-", hasIoWait ? "-" : null)
                        : new StepRow(marker, name, duration, Cpu(window.CpuBusyAvg, cores), Cpu(window.CpuBusyMax, cores), Bytes(window.MemUsedMax),
                            hasIoWait ? Pct(window.CpuIoWaitAvg) : null));
                }
                var header = new StepRow("#", "Step", "Duration", "CPU avg" + coresNote, "CPU peak", "Memory peak", hasIoWait ? "IO wait avg" : null);
                table = new StepTable(header, rows);
            }

            return new Report(headline.ToString(), scope, charts, notes, table);
        }

        // A bar chart on a fixed 0-100% scale. Each row holds eight levels, so the chart resolves
        // ChartRows * 8 steps. Fewer columns than ChartColumns stretch to the full width.
        private static List<string> Chart(MachineStatsAggregate[] columns, Func<MachineStatsAggregate, double> pct)
        {
            var eighths = new int[ChartColumns];
            for (int x = 0; x < ChartColumns; x++)
            {
                var column = columns[(int)((long)x * columns.Length / ChartColumns)];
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

        // Elapsed-time labels under the axis ticks, then one marker per step at the column where it started.
        // Markers that share a column spread out in step order, so every marked step stays visible.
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
            var at = new int[count];
            for (int i = 0; i < count; i++)
            {
                int x = span <= TimeSpan.Zero
                    ? 0
                    : (int)Math.Clamp(Math.Floor((timedSteps[i].StartedAt.Value - firstUtc) / span * ChartColumns), 0, ChartColumns - 1);
                at[i] = i == 0 ? x : Math.Max(x, at[i - 1] + 1);
            }
            for (int i = count - 1; i >= 0; i--)
            {
                at[i] = Math.Min(at[i], i == count - 1 ? ChartColumns - 1 : at[i + 1] - 1);
            }

            var markers = new char[ChartColumns];
            Array.Fill(markers, ' ');
            for (int i = 0; i < count; i++)
            {
                markers[at[i]] = StepMarkers[i];
            }
            result.Add(("Steps " + new string(markers)).TrimEnd());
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
                if (char.IsControl(sb[i]))
                {
                    sb[i] = ' ';
                }
            }
            return sb.ToString().Trim();
        }

        // Rows are indented so a step name can never start a line with a log command such as ##[group].
        private static string LogRow(StepRow row)
        {
            string name = row.Name.Length <= StepNameWidth ? row.Name : row.Name.Substring(0, StepNameWidth - 1) + "…";
            string line = Invariant($"  {row.Marker,-2} {name,-StepNameWidth}  {row.Duration,-8}  {row.CpuAvg,-22}  {row.CpuPeak,-17}  {row.MemPeak,-11}");
            return (row.IoWait == null ? line : line + "  " + row.IoWait).TrimEnd();
        }

        private static List<string> MarkdownCells(StepRow row)
        {
            var cells = new List<string> { row.Marker, EscapeMarkdown(row.Name), row.Duration, row.CpuAvg, row.CpuPeak, row.MemPeak };
            if (row.IoWait != null)
            {
                cells.Add(row.IoWait);
            }
            return cells;
        }

        private static string MarkdownRow(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |";

        // Step names can come from expressions. Escaping every ASCII punctuation character keeps a name
        // from breaking the table or rendering as HTML, a link, a mention, or emphasis.
        private static string EscapeMarkdown(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c)))
                {
                    sb.Append('\\');
                }
                sb.Append(c);
            }
            return sb.ToString();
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
