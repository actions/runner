using System;
using System.Diagnostics;

namespace GitHub.Runner.Worker.MachineStats
{
    // One raw cumulative snapshot from the OS. CPU fields are cumulative ticks in the OS's own unit,
    // with busy + idle + iowait = total.
    public readonly struct MachineCounters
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

    // Machine state over the interval (StartUtc, EndUtc], derived from two consecutive snapshots.
    public readonly struct MachineSample
    {
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; init; }
        public double CpuBusyPct { get; init; }
        public double CpuIoWaitPct { get; init; }
        public double CpuStealPct { get; init; }
        public ulong MemTotalBytes { get; init; }
        public ulong MemUsedBytes { get; init; }
        public ulong? SwapUsedBytes { get; init; }
        public double? PsiCpuPct { get; init; }
        public double? PsiMemPct { get; init; }
        public double? PsiIoPct { get; init; }

        public static bool TryDerive(in MachineCounters prev, in MachineCounters cur, out MachineSample sample)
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
            // proc(5): the iowait counter "may decrease in certain conditions", so a decrease is noise, not a reset.
            ulong ioWait = cur.CpuIoWait > prev.CpuIoWait ? cur.CpuIoWait - prev.CpuIoWait : 0;
            double total = (double)busy + (cur.CpuIdle - prev.CpuIdle) + ioWait;
            if (total <= 0)
            {
                return false;
            }

            double elapsedUs = elapsedTicks * 1_000_000.0 / Stopwatch.Frequency;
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
                CpuBusyPct = 100.0 * busy / total,
                CpuIoWaitPct = 100.0 * ioWait / total,
                CpuStealPct = 100.0 * (cur.CpuSteal - prev.CpuSteal) / total,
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

    // Mergeable summary of samples. Holds exactly what the report prints.
    public struct MachineStatsAggregate
    {
        public int Count;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public double CpuBusySum;
        public double CpuBusyMax;
        public double CpuIoWaitSum;
        public double CpuIoWaitMax;
        public double CpuStealSum;
        public ulong MemTotalBytes;
        public ulong MemUsedMax;
        public bool HasSwap;
        public ulong SwapUsedMax;
        public int PsiCount;
        public double PsiCpuSum;
        public double PsiCpuMax;
        public double PsiMemSum;
        public double PsiMemMax;
        public double PsiIoSum;
        public double PsiIoMax;

        public readonly double CpuBusyAvg => Count == 0 ? 0 : CpuBusySum / Count;
        public readonly double CpuIoWaitAvg => Count == 0 ? 0 : CpuIoWaitSum / Count;
        public readonly double CpuStealAvg => Count == 0 ? 0 : CpuStealSum / Count;
        public readonly double PsiCpuAvg => PsiCount == 0 ? 0 : PsiCpuSum / PsiCount;
        public readonly double PsiMemAvg => PsiCount == 0 ? 0 : PsiMemSum / PsiCount;
        public readonly double PsiIoAvg => PsiCount == 0 ? 0 : PsiIoSum / PsiCount;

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
            CpuBusySum += s.CpuBusyPct;
            CpuBusyMax = Math.Max(CpuBusyMax, s.CpuBusyPct);
            CpuIoWaitSum += s.CpuIoWaitPct;
            CpuIoWaitMax = Math.Max(CpuIoWaitMax, s.CpuIoWaitPct);
            CpuStealSum += s.CpuStealPct;
            MemTotalBytes = Math.Max(MemTotalBytes, s.MemTotalBytes);
            MemUsedMax = Math.Max(MemUsedMax, s.MemUsedBytes);
            if (s.SwapUsedBytes is ulong swap)
            {
                HasSwap = true;
                SwapUsedMax = Math.Max(SwapUsedMax, swap);
            }
            if (s.PsiCpuPct is double cpu && s.PsiMemPct is double mem && s.PsiIoPct is double io)
            {
                PsiCount++;
                PsiCpuSum += cpu;
                PsiCpuMax = Math.Max(PsiCpuMax, cpu);
                PsiMemSum += mem;
                PsiMemMax = Math.Max(PsiMemMax, mem);
                PsiIoSum += io;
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
            CpuBusySum += o.CpuBusySum;
            CpuBusyMax = Math.Max(CpuBusyMax, o.CpuBusyMax);
            CpuIoWaitSum += o.CpuIoWaitSum;
            CpuIoWaitMax = Math.Max(CpuIoWaitMax, o.CpuIoWaitMax);
            CpuStealSum += o.CpuStealSum;
            MemTotalBytes = Math.Max(MemTotalBytes, o.MemTotalBytes);
            MemUsedMax = Math.Max(MemUsedMax, o.MemUsedMax);
            HasSwap |= o.HasSwap;
            SwapUsedMax = Math.Max(SwapUsedMax, o.SwapUsedMax);
            PsiCount += o.PsiCount;
            PsiCpuSum += o.PsiCpuSum;
            PsiCpuMax = Math.Max(PsiCpuMax, o.PsiCpuMax);
            PsiMemSum += o.PsiMemSum;
            PsiMemMax = Math.Max(PsiMemMax, o.PsiMemMax);
            PsiIoSum += o.PsiIoSum;
            PsiIoMax = Math.Max(PsiIoMax, o.PsiIoMax);
        }
    }

    // Time-ordered aggregates in a fixed preallocated array. When the array fills, adjacent pairs
    // merge and each bucket covers twice as many samples, so memory is bounded for any job length
    // and Add never allocates.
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

        public int BucketCount => _used;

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

        // Buckets whose time span overlaps (startUtc, endUtc). A bucket that straddles a boundary
        // counts on both sides, so a step shorter than one sample still gets the sample covering it.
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

        // Merges consecutive buckets into at most maxColumns time-ordered columns.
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
