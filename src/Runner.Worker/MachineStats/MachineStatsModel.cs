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
        public double CpuBusyPct { get; init; }
        public double CpuIoWaitPct { get; init; }
        public double CpuStealPct { get; init; }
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
            if (!TryStallPct(prev.PsiCpuSomeUs, cur.PsiCpuSomeUs, elapsedUs, out var psiCpu) ||
                !TryStallPct(prev.PsiMemSomeUs, cur.PsiMemSomeUs, elapsedUs, out var psiMem) ||
                !TryStallPct(prev.PsiIoSomeUs, cur.PsiIoSomeUs, elapsedUs, out var psiIo))
            {
                return false;
            }

            sample = new MachineSample
            {
                StartUtc = prev.UtcTime,
                EndUtc = cur.UtcTime,
                Seconds = seconds,
                CpuBusyPct = 100.0 * busy / total,
                CpuIoWaitPct = 100.0 * ioWait / total,
                CpuStealPct = 100.0 * steal / total,
                MemTotalBytes = cur.MemTotalBytes,
                MemUsedBytes = cur.MemUsedBytes,
                SwapUsedBytes = cur.SwapUsedBytes,
                PsiCpuPct = psiCpu,
                PsiMemPct = psiMem,
                PsiIoPct = psiIo,
            };
            return true;
        }

        private static bool TryStallPct(ulong? prev, ulong? cur, double elapsedUs, out double? pct)
        {
            pct = null;
            if (prev is not ulong p || cur is not ulong c)
            {
                return true;
            }

            if (c < p)
            {
                return false;
            }

            pct = Math.Min(100.0, 100.0 * (c - p) / elapsedUs);
            return true;
        }
    }

    public struct MachineStatsAggregate
    {
        public int Count;
        public double Seconds;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public double CpuBusyPctSeconds;
        public double CpuBusyMax;
        public double CpuIoWaitPctSeconds;
        public double CpuIoWaitMax;
        public double CpuStealPctSeconds;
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

        public readonly double CpuBusyAvg => Average(CpuBusyPctSeconds, Seconds);
        public readonly double CpuIoWaitAvg => Average(CpuIoWaitPctSeconds, Seconds);
        public readonly double CpuStealAvg => Average(CpuStealPctSeconds, Seconds);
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
            CpuBusyPctSeconds += s.CpuBusyPct * s.Seconds;
            CpuBusyMax = Math.Max(CpuBusyMax, s.CpuBusyPct);
            CpuIoWaitPctSeconds += s.CpuIoWaitPct * s.Seconds;
            CpuIoWaitMax = Math.Max(CpuIoWaitMax, s.CpuIoWaitPct);
            CpuStealPctSeconds += s.CpuStealPct * s.Seconds;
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
            CpuBusyPctSeconds += o.CpuBusyPctSeconds;
            CpuBusyMax = Math.Max(CpuBusyMax, o.CpuBusyMax);
            CpuIoWaitPctSeconds += o.CpuIoWaitPctSeconds;
            CpuIoWaitMax = Math.Max(CpuIoWaitMax, o.CpuIoWaitMax);
            CpuStealPctSeconds += o.CpuStealPctSeconds;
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

        private static double Average(double pctSeconds, double seconds) => seconds > 0 ? pctSeconds / seconds : 0;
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
            int columns = Math.Min(maxColumns, _used);
            var result = new MachineStatsAggregate[columns];
            for (int i = 0; i < _used; i++)
            {
                result[(int)((long)i * columns / _used)].Merge(in _buckets[i]);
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
