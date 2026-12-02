using System;
using System.Diagnostics;

namespace GitHub.Runner.Worker.MachineStats
{
    internal readonly struct MachineCounters
    {
        public long TimestampTicks { get; init; }
        public DateTime UtcTime { get; init; }
        public ulong CpuBusy { get; init; }
        public ulong CpuIdle { get; init; }
        public ulong CpuIoWait { get; init; }
        public ulong CpuSteal { get; init; }
        public ulong MemTotalBytes { get; init; }
        public ulong MemUsedBytes { get; init; }
        public ulong? SwapTotalBytes { get; init; }
        public ulong? SwapUsedBytes { get; init; }
        public ulong? PsiCpuSomeUs { get; init; }
        public ulong? PsiMemSomeUs { get; init; }
        public ulong? PsiIoSomeUs { get; init; }
    }

    public readonly struct MachineSample
    {
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; init; }
        public DateTime MemoryUtc { get; init; }
        public double Seconds { get; init; }
        public double CpuTotalTicks { get; init; }
        public double CpuBusyTicks { get; init; }
        public double CpuIoWaitTicks { get; init; }
        public double CpuStealTicks { get; init; }
        public double CpuBusyPct => CpuTotalTicks > 0 ? 100.0 * CpuBusyTicks / CpuTotalTicks : 0;
        public double CpuIoWaitPct => CpuTotalTicks > 0 ? 100.0 * CpuIoWaitTicks / CpuTotalTicks : 0;
        public double CpuStealPct => CpuTotalTicks > 0 ? 100.0 * CpuStealTicks / CpuTotalTicks : 0;
        public ulong MemTotalBytes { get; init; }
        public ulong MemUsedBytes { get; init; }
        public ulong? SwapUsedBytes { get; init; }
        public double? PsiCpuPct { get; init; }
        public double? PsiMemPct { get; init; }
        public double? PsiIoPct { get; init; }

        internal static bool TryDerive(in MachineCounters prev, in MachineCounters cur, out MachineSample sample)
        {
            long elapsedTicks = cur.TimestampTicks - prev.TimestampTicks;
            double seconds = elapsedTicks > 0 ? (double)elapsedTicks / Stopwatch.Frequency : 0;
            double elapsedUs = seconds * 1_000_000.0;
            bool validCpu = elapsedTicks > 0 &&
                cur.CpuBusy >= prev.CpuBusy &&
                cur.CpuIdle >= prev.CpuIdle &&
                cur.CpuSteal >= prev.CpuSteal;
            ulong busy = validCpu ? cur.CpuBusy - prev.CpuBusy : 0;
            ulong ioWait = cur.CpuIoWait > prev.CpuIoWait ? cur.CpuIoWait - prev.CpuIoWait : 0;
            ulong steal = validCpu ? cur.CpuSteal - prev.CpuSteal : 0;
            double total = validCpu
                ? (double)busy + (cur.CpuIdle - prev.CpuIdle) + ioWait + steal
                : 0;
            validCpu &= total > 0;

            sample = new MachineSample
            {
                StartUtc = prev.UtcTime,
                EndUtc = cur.UtcTime,
                MemoryUtc = cur.UtcTime,
                Seconds = seconds,
                CpuTotalTicks = validCpu ? total : 0,
                CpuBusyTicks = validCpu ? busy : 0,
                CpuIoWaitTicks = validCpu ? ioWait : 0,
                CpuStealTicks = validCpu ? steal : 0,
                MemTotalBytes = cur.MemTotalBytes,
                MemUsedBytes = cur.MemUsedBytes,
                SwapUsedBytes = cur.SwapUsedBytes,
                PsiCpuPct = elapsedTicks > 0 ? StallPct(prev.PsiCpuSomeUs, cur.PsiCpuSomeUs, elapsedUs) : null,
                PsiMemPct = elapsedTicks > 0 ? StallPct(prev.PsiMemSomeUs, cur.PsiMemSomeUs, elapsedUs) : null,
                PsiIoPct = elapsedTicks > 0 ? StallPct(prev.PsiIoSomeUs, cur.PsiIoSomeUs, elapsedUs) : null,
            };
            return validCpu;
        }

        internal static MachineSample Snapshot(in MachineCounters current)
        {
            return new MachineSample
            {
                StartUtc = current.UtcTime,
                EndUtc = current.UtcTime,
                MemoryUtc = current.UtcTime,
                MemTotalBytes = current.MemTotalBytes,
                MemUsedBytes = current.MemUsedBytes,
                SwapUsedBytes = current.SwapUsedBytes,
            };
        }

        private static double? StallPct(ulong? prev, ulong? cur, double elapsedUs)
        {
            if (prev is not ulong p || cur is not ulong c || c < p)
            {
                return null;
            }

            return Math.Min(100.0, 100.0 * (c - p) / elapsedUs);
        }
    }

    public struct MachineStatsAggregate
    {
        public int Count;
        public int MemoryCount;
        public int PsiCount;
        public double Seconds;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public DateTime CpuFirstUtc;
        public DateTime CpuLastUtc;
        public double CpuTotalTicks;
        public double CpuBusyTicks;
        public double CpuBusyMax;
        public double CpuIoWaitTicks;
        public double CpuIoWaitMax;
        public double CpuStealTicks;
        public ulong MemTotalBytes;
        public ulong MemUsedMax;
        public DateTime MemUsedMaxUtc;
        public bool HasSwap;
        public ulong SwapUsedMax;
        public double PsiSeconds;
        public double PsiCpuPctSeconds;
        public double PsiCpuMax;
        public double PsiMemPctSeconds;
        public double PsiMemMax;
        public double PsiIoPctSeconds;
        public double PsiIoMax;

        public readonly double CpuBusyAvg => 100.0 * Average(CpuBusyTicks, CpuTotalTicks);
        public readonly double CpuIoWaitAvg => 100.0 * Average(CpuIoWaitTicks, CpuTotalTicks);
        public readonly double CpuStealAvg => 100.0 * Average(CpuStealTicks, CpuTotalTicks);
        public readonly bool HasPsi => PsiCount > 0;
        public readonly double PsiCpuAvg => Average(PsiCpuPctSeconds, PsiSeconds);
        public readonly double PsiMemAvg => Average(PsiMemPctSeconds, PsiSeconds);
        public readonly double PsiIoAvg => Average(PsiIoPctSeconds, PsiSeconds);

        public void Add(in MachineSample s)
        {
            if (MemoryCount == 0 || s.StartUtc < FirstUtc)
            {
                FirstUtc = s.StartUtc;
            }
            if (MemoryCount == 0 || s.EndUtc > LastUtc)
            {
                LastUtc = s.EndUtc;
            }

            bool firstMemorySample = MemoryCount == 0;
            MemoryCount++;
            MemTotalBytes = Math.Max(MemTotalBytes, s.MemTotalBytes);
            if (firstMemorySample || s.MemUsedBytes >= MemUsedMax)
            {
                MemUsedMax = s.MemUsedBytes;
                MemUsedMaxUtc = s.MemoryUtc;
            }
            if (s.SwapUsedBytes is ulong swap)
            {
                HasSwap = true;
                SwapUsedMax = Math.Max(SwapUsedMax, swap);
            }
            if (s.CpuTotalTicks > 0)
            {
                if (Count == 0 || s.StartUtc < CpuFirstUtc)
                {
                    CpuFirstUtc = s.StartUtc;
                }
                if (Count == 0 || s.EndUtc > CpuLastUtc)
                {
                    CpuLastUtc = s.EndUtc;
                }
                Count++;
                Seconds += s.Seconds;
                CpuTotalTicks += s.CpuTotalTicks;
                CpuBusyTicks += s.CpuBusyTicks;
                CpuBusyMax = Math.Max(CpuBusyMax, s.CpuBusyPct);
                CpuIoWaitTicks += s.CpuIoWaitTicks;
                CpuIoWaitMax = Math.Max(CpuIoWaitMax, s.CpuIoWaitPct);
                CpuStealTicks += s.CpuStealTicks;
            }
            if (s.Seconds > 0 && s.PsiCpuPct is double cpu && s.PsiMemPct is double mem && s.PsiIoPct is double io)
            {
                PsiCount++;
                PsiSeconds += s.Seconds;
                PsiCpuPctSeconds += cpu * s.Seconds;
                PsiCpuMax = Math.Max(PsiCpuMax, cpu);
                PsiMemPctSeconds += mem * s.Seconds;
                PsiMemMax = Math.Max(PsiMemMax, mem);
                PsiIoPctSeconds += io * s.Seconds;
                PsiIoMax = Math.Max(PsiIoMax, io);
            }
        }

        public void Merge(in MachineStatsAggregate o)
        {
            Merge(in o, includeCpu: true, includeMemory: true);
        }

        internal void Merge(in MachineStatsAggregate o, bool includeCpu, bool includeMemory)
        {
            bool mergeMemory = includeMemory && o.MemoryCount > 0;
            bool mergeCpu = includeCpu && o.Count > 0;
            bool mergePsi = includeCpu && o.PsiCount > 0;
            if (!mergeMemory && !mergeCpu && !mergePsi)
            {
                return;
            }

            if ((MemoryCount == 0 && Count == 0 && PsiCount == 0) || o.FirstUtc < FirstUtc)
            {
                FirstUtc = o.FirstUtc;
            }
            if ((MemoryCount == 0 && Count == 0 && PsiCount == 0) || o.LastUtc > LastUtc)
            {
                LastUtc = o.LastUtc;
            }

            if (mergeCpu)
            {
                if (Count == 0 || o.CpuFirstUtc < CpuFirstUtc)
                {
                    CpuFirstUtc = o.CpuFirstUtc;
                }
                if (Count == 0 || o.CpuLastUtc > CpuLastUtc)
                {
                    CpuLastUtc = o.CpuLastUtc;
                }
                Count += o.Count;
                Seconds += o.Seconds;
                CpuTotalTicks += o.CpuTotalTicks;
                CpuBusyTicks += o.CpuBusyTicks;
                CpuBusyMax = Math.Max(CpuBusyMax, o.CpuBusyMax);
                CpuIoWaitTicks += o.CpuIoWaitTicks;
                CpuIoWaitMax = Math.Max(CpuIoWaitMax, o.CpuIoWaitMax);
                CpuStealTicks += o.CpuStealTicks;
            }
            if (mergeMemory)
            {
                bool firstMemoryAggregate = MemoryCount == 0;
                MemoryCount += o.MemoryCount;
                MemTotalBytes = Math.Max(MemTotalBytes, o.MemTotalBytes);
                if (firstMemoryAggregate || o.MemUsedMax > MemUsedMax || (o.MemUsedMax == MemUsedMax && o.MemUsedMaxUtc > MemUsedMaxUtc))
                {
                    MemUsedMax = o.MemUsedMax;
                    MemUsedMaxUtc = o.MemUsedMaxUtc;
                }
                HasSwap |= o.HasSwap;
                SwapUsedMax = Math.Max(SwapUsedMax, o.SwapUsedMax);
            }
            if (mergePsi)
            {
                PsiCount += o.PsiCount;
                PsiSeconds += o.PsiSeconds;
                PsiCpuPctSeconds += o.PsiCpuPctSeconds;
                PsiCpuMax = Math.Max(PsiCpuMax, o.PsiCpuMax);
                PsiMemPctSeconds += o.PsiMemPctSeconds;
                PsiMemMax = Math.Max(PsiMemMax, o.PsiMemMax);
                PsiIoPctSeconds += o.PsiIoPctSeconds;
                PsiIoMax = Math.Max(PsiIoMax, o.PsiIoMax);
            }
        }

        private static double Average(double numerator, double denominator) => denominator > 0 ? numerator / denominator : 0;
    }

    public sealed class MachineStatsBuckets
    {
        public const int DefaultCapacity = 1024;

        private readonly MachineStatsAggregate[] _buckets;
        private int _used;
        private int _samplesPerBucket = 1;

        public MachineStatsBuckets(int capacity = DefaultCapacity)
        {
            if (capacity < 2 || capacity % 2 != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be an even number >= 2.");
            }
            _buckets = new MachineStatsAggregate[capacity];
        }

        public int CpuCount { get; init; }

        public bool CpuIsProcessorGroup { get; init; }

        public bool UsesLinuxProcView { get; init; }

        public int BucketCount => _used;

        public int SamplesPerBucket => _samplesPerBucket;

        public void Add(in MachineSample sample)
        {
            if (_used == 0 || _buckets[_used - 1].MemoryCount >= _samplesPerBucket)
            {
                if (_used == _buckets.Length)
                {
                    Compact();
                }
                _buckets[_used++] = default;
            }
            _buckets[_used - 1].Add(in sample);
        }

        public MachineStatsAggregate Total()
        {
            var total = default(MachineStatsAggregate);
            for (int i = 0; i < _used; i++)
            {
                total.Merge(in _buckets[i]);
            }
            return total;
        }

        public MachineStatsAggregate Window(DateTime startUtc, DateTime endUtc)
        {
            var window = default(MachineStatsAggregate);
            for (int i = 0; i < _used; i++)
            {
                ref readonly var b = ref _buckets[i];
                bool cpuOverlaps = b.Count > 0 && b.CpuFirstUtc < endUtc && b.CpuLastUtc > startUtc;
                bool memoryPeakInWindow = b.MemoryCount > 0 && startUtc <= b.MemUsedMaxUtc && b.MemUsedMaxUtc < endUtc;
                if (cpuOverlaps || memoryPeakInWindow)
                {
                    window.Merge(in b, includeCpu: cpuOverlaps, includeMemory: memoryPeakInWindow);
                }
            }
            return window;
        }

        public MachineStatsAggregate[] Columns(int maxColumns)
        {
            if (maxColumns <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxColumns));
            }
            if (_used == 0)
            {
                return Array.Empty<MachineStatsAggregate>();
            }

            var total = Total();
            var result = new MachineStatsAggregate[maxColumns];
            long spanTicks = (total.LastUtc - total.FirstUtc).Ticks;
            if (spanTicks <= 0)
            {
                Array.Fill(result, total);
                return result;
            }

            for (int i = 0; i < _used; i++)
            {
                ref readonly var bucket = ref _buckets[i];
                int first = (int)Math.Clamp(Math.Floor((double)(bucket.FirstUtc - total.FirstUtc).Ticks * maxColumns / spanTicks), 0, maxColumns - 1);
                int end = (int)Math.Clamp(Math.Ceiling((double)(bucket.LastUtc - total.FirstUtc).Ticks * maxColumns / spanTicks), first + 1, maxColumns);
                for (int column = first; column < end; column++)
                {
                    result[column].Merge(in bucket);
                }
            }
            return result;
        }

        private void Compact()
        {
            int half = _buckets.Length / 2;
            for (int i = 0; i < half; i++)
            {
                var merged = _buckets[2 * i];
                merged.Merge(in _buckets[2 * i + 1]);
                _buckets[i] = merged;
            }
            Array.Clear(_buckets, half, half);
            _used = half;
            _samplesPerBucket *= 2;
        }
    }
}
