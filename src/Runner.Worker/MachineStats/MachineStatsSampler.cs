using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Runner.Common;
using GitHub.Runner.Sdk;

namespace GitHub.Runner.Worker.MachineStats
{
    [ServiceLocator(Default = typeof(MachineStatsSampler))]
    public interface IMachineStatsSampler : IRunnerService
    {
        void Start();

        // Null when sampling never started (no counters source for this OS).
        Task<MachineStatsBuckets> StopAsync();
    }

    public sealed class MachineStatsSampler : RunnerService, IMachineStatsSampler
    {
        internal const int MaxConsecutiveReadFailures = 5;

        private readonly TimeSpan _interval;
        private MachineCountersSource _source;
        private MachineStatsBuckets _buckets;
        private MachineCounters _prev;
        private bool _hasPrev;
        private bool _failed;
        private CancellationTokenSource _cts;
        private Task _loop;

        public MachineStatsSampler()
            : this(null, TimeSpan.FromSeconds(1))
        {
        }

        internal MachineStatsSampler(MachineCountersSource source, TimeSpan interval)
        {
            _source = source;
            _interval = interval;
        }

        // The server flag is a kill switch in both directions. Without it, a job's own env decides,
        // so a job can opt out of a runner-wide opt-in.
        public static bool IsEnabled(bool? serverFlag, string jobEnvValue, string processEnvValue)
        {
            return serverFlag ?? ParseBoolean(jobEnvValue) ?? ParseBoolean(processEnvValue) ?? false;
        }

        public static bool IsInContainer()
        {
            return File.Exists("/.dockerenv")
                || File.Exists("/run/.containerenv")
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST"));
        }

        public void Start()
        {
            if (_loop != null)
            {
                return;
            }

            try
            {
                _source ??= MachineCountersSource.ForCurrentOS();
            }
            catch (Exception ex)
            {
                Trace.Info($"Machine stats unavailable: {ex.Message}");
                return;
            }

            if (_source == null)
            {
                Trace.Info("Machine stats unavailable on this OS.");
                return;
            }

            _buckets = new MachineStatsBuckets();
            _cts = new CancellationTokenSource();
            Capture();
            _loop = SampleLoopAsync(_cts.Token);
        }

        public async Task<MachineStatsBuckets> StopAsync()
        {
            if (_loop == null)
            {
                return null;
            }

            _cts.Cancel();
            await _loop.ConfigureAwait(false);
            _cts.Dispose();
            _loop = null;

            if (!_failed)
            {
                Capture();
            }
            return _buckets;
        }

        private async Task SampleLoopAsync(CancellationToken token)
        {
            try
            {
                using var timer = new PeriodicTimer(_interval);
                int failures = 0;
                while (!_failed && await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    failures = Capture() ? 0 : failures + 1;
                    if (failures >= MaxConsecutiveReadFailures)
                    {
                        Trace.Info($"Machine stats sampling stopped after {failures} failed reads.");
                        _failed = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _failed = true;
                Trace.Info($"Machine stats sampling stopped: {ex.Message}");
            }
        }

        private bool Capture()
        {
            try
            {
                if (!_source.TryRead(out var current))
                {
                    return false;
                }

                if (_hasPrev && MachineSample.TryDerive(in _prev, in current, out var sample))
                {
                    _buckets.Add(in sample);
                }
                _prev = current;
                _hasPrev = true;
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Trace.Info($"Machine stats sampling stopped: {ex.Message}");
                return false;
            }
        }

        private static bool? ParseBoolean(string value)
        {
            bool asTrue = StringUtil.ConvertToBoolean(value, defaultValue: true);
            bool asFalse = StringUtil.ConvertToBoolean(value, defaultValue: false);
            return asTrue == asFalse ? asTrue : null;
        }
    }
}
