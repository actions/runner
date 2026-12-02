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
            sample = default;
            long elapsedTicks = cur.TimestampTicks - prev.TimestampTicks;
            if (elapsedTicks <= 0 ||
                cur.CpuBusy < prev.CpuBusy ||
                cur.CpuIdle < prev.CpuIdle ||
                cur.CpuSteal < prev.CpuSteal)
            {
                return false;
            }

            ulong busy = cur.CpuBusy - prev.CpuBusy;
            ulong ioWait = cur.CpuIoWait > prev.CpuIoWait ? cur.CpuIoWait - prev.CpuIoWait : 0;
            ulong steal = cur.CpuSteal - prev.CpuSteal;
            double total = (double)busy + (cur.CpuIdle - prev.CpuIdle) + ioWait + steal;
            if (total <= 0)
            {
                return false;
            }

            double seconds = (double)elapsedTicks / Stopwatch.Frequency;
            double elapsedUs = seconds * 1_000_000.0;

            sample = new MachineSample
            {
                StartUtc = prev.UtcTime,
                EndUtc = cur.UtcTime,
                Seconds = seconds,
                CpuTotalTicks = total,
                CpuBusyTicks = busy,
                CpuIoWaitTicks = ioWait,
                CpuStealTicks = steal,
                MemTotalBytes = cur.MemTotalBytes,
                MemUsedBytes = cur.MemUsedBytes,
                SwapUsedBytes = cur.SwapUsedBytes,
                PsiCpuPct = StallPct(prev.PsiCpuSomeUs, cur.PsiCpuSomeUs, elapsedUs),
                PsiMemPct = StallPct(prev.PsiMemSomeUs, cur.PsiMemSomeUs, elapsedUs),
                PsiIoPct = StallPct(prev.PsiIoSomeUs, cur.PsiIoSomeUs, elapsedUs),
            };
            return true;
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
        public double Seconds;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public double CpuTotalTicks;
        public double CpuBusyTicks;
        public double CpuBusyMax;
        public double CpuIoWaitTicks;
        public double CpuIoWaitMax;
        public double CpuStealTicks;
        public ulong MemTotalBytes;
        public ulong MemUsedMax;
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
        public readonly bool HasPsi => PsiSeconds > 0;
        public readonly double PsiCpuAvg => Average(PsiCpuPctSeconds, PsiSeconds);
        public readonly double PsiMemAvg => Average(PsiMemPctSeconds, PsiSeconds);
        public readonly double PsiIoAvg => Average(PsiIoPctSeconds, PsiSeconds);

        public void Add(in MachineSample s)
        {
            if (Count == 0 || s.StartUtc < FirstUtc)
            {
                FirstUtc = s.StartUtc;
            }
            if (Count == 0 || s.EndUtc > LastUtc)
            {
                LastUtc = s.EndUtc;
            }

            Count++;
            Seconds += s.Seconds;
            CpuTotalTicks += s.CpuTotalTicks;
            CpuBusyTicks += s.CpuBusyTicks;
            CpuBusyMax = Math.Max(CpuBusyMax, s.CpuBusyPct);
            CpuIoWaitTicks += s.CpuIoWaitTicks;
            CpuIoWaitMax = Math.Max(CpuIoWaitMax, s.CpuIoWaitPct);
            CpuStealTicks += s.CpuStealTicks;
            MemTotalBytes = Math.Max(MemTotalBytes, s.MemTotalBytes);
            MemUsedMax = Math.Max(MemUsedMax, s.MemUsedBytes);
            if (s.SwapUsedBytes is ulong swap)
            {
                HasSwap = true;
                SwapUsedMax = Math.Max(SwapUsedMax, swap);
            }
            if (s.PsiCpuPct is double cpu && s.PsiMemPct is double mem && s.PsiIoPct is double io)
            {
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
            if (o.Count == 0)
            {
                return;
            }
            if (Count == 0 || o.FirstUtc < FirstUtc)
            {
                FirstUtc = o.FirstUtc;
            }
            if (Count == 0 || o.LastUtc > LastUtc)
            {
                LastUtc = o.LastUtc;
            }

            Count += o.Count;
            Seconds += o.Seconds;
            CpuTotalTicks += o.CpuTotalTicks;
            CpuBusyTicks += o.CpuBusyTicks;
            CpuBusyMax = Math.Max(CpuBusyMax, o.CpuBusyMax);
            CpuIoWaitTicks += o.CpuIoWaitTicks;
            CpuIoWaitMax = Math.Max(CpuIoWaitMax, o.CpuIoWaitMax);
            CpuStealTicks += o.CpuStealTicks;
            MemTotalBytes = Math.Max(MemTotalBytes, o.MemTotalBytes);
            MemUsedMax = Math.Max(MemUsedMax, o.MemUsedMax);
            HasSwap |= o.HasSwap;
            SwapUsedMax = Math.Max(SwapUsedMax, o.SwapUsedMax);
            PsiSeconds += o.PsiSeconds;
            PsiCpuPctSeconds += o.PsiCpuPctSeconds;
            PsiCpuMax = Math.Max(PsiCpuMax, o.PsiCpuMax);
            PsiMemPctSeconds += o.PsiMemPctSeconds;
            PsiMemMax = Math.Max(PsiMemMax, o.PsiMemMax);
            PsiIoPctSeconds += o.PsiIoPctSeconds;
            PsiIoMax = Math.Max(PsiIoMax, o.PsiIoMax);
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

        public int BucketCount => _used;

        public int SamplesPerBucket => _samplesPerBucket;

        public void Add(in MachineSample sample)
        {
            if (_used == 0 || _buckets[_used - 1].Count >= _samplesPerBucket)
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
                if (b.FirstUtc < endUtc && b.LastUtc > startUtc)
                {
                    window.Merge(in b);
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
