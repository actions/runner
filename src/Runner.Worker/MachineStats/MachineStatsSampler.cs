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

        Task<MachineStatsBuckets> StopAsync();
    }

    public sealed class MachineStatsSampler : RunnerService, IMachineStatsSampler
    {
        internal const int MaxConsecutiveReadFailures = 5;
        internal static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(5);

        private readonly MachineCountersSource _source;
        private readonly TimeSpan _interval;
        private readonly TimeSpan _stopTimeout;
        private CancellationTokenSource _cts;
        private TaskCompletionSource<MachineStatsBuckets> _done;
        private string _stopReason;

        public MachineStatsSampler()
            : this(null, TimeSpan.FromSeconds(1))
        {
        }

        internal MachineStatsSampler(MachineCountersSource source, TimeSpan interval, TimeSpan? stopTimeout = null)
        {
            _source = source;
            _interval = interval;
            _stopTimeout = stopTimeout ?? DefaultStopTimeout;
        }

        public static bool IsEnabled(bool? serverFlag, string workflowEnvValue, string runnerEnvValue)
        {
            if (serverFlag == false)
            {
                return false;
            }

            return ParseBoolean(workflowEnvValue) ?? ParseBoolean(runnerEnvValue) ?? serverFlag ?? false;
        }

        public static bool IsInContainer()
        {
            return File.Exists("/.dockerenv")
                || File.Exists("/run/.containerenv")
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST"));
        }

        public void Start()
        {
            if (_done != null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _done = new TaskCompletionSource<MachineStatsBuckets>(TaskCreationOptions.RunContinuationsAsynchronously);
            var token = _cts.Token;
            var thread = new Thread(() => Run(token))
            {
                IsBackground = true,
                Name = "MachineStatsSampler",
            };
            thread.Start();
        }

        public async Task<MachineStatsBuckets> StopAsync()
        {
            var cts = _cts;
            if (cts == null)
            {
                return null;
            }

            _cts = null;
            cts.Cancel();
            MachineStatsBuckets buckets;
            try
            {
                buckets = await _done.Task.WaitAsync(_stopTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Trace.Info("Machine stats sampling did not stop in time.");
                return null;
            }

            cts.Dispose();
            if (_stopReason != null)
            {
                Trace.Info($"Machine stats sampling stopped early: {_stopReason}");
            }
            return buckets;
        }

        private void Run(CancellationToken token)
        {
            MachineStatsBuckets buckets = null;
            try
            {
                var source = _source ?? MachineCountersSource.ForCurrentOS();
                buckets = new MachineStatsBuckets
                {
                    CpuCount = source.CpuCount,
                    CpuIsProcessorGroup = source.CpuIsProcessorGroup,
                    UsesLinuxProcView = source.UsesLinuxProcView,
                };
                var prev = default(MachineCounters);
                bool hasPrev = false;

                bool Capture()
                {
                    if (!source.TryRead(out var current))
                    {
                        return false;
                    }

                    if (hasPrev)
                    {
                        MachineSample.TryDerive(in prev, in current, out var sample);
                        buckets.Add(in sample);
                    }
                    else
                    {
                        var sample = MachineSample.Snapshot(in current);
                        buckets.Add(in sample);
                    }
                    prev = current;
                    hasPrev = true;
                    return true;
                }

                int failures = 0;
                do
                {
                    failures = Capture() ? 0 : failures + 1;
                    if (failures >= MaxConsecutiveReadFailures)
                    {
                        _stopReason = $"{failures} reads failed in a row";
                        return;
                    }
                }
                while (!token.WaitHandle.WaitOne(_interval));

                Capture();
            }
            catch (Exception ex)
            {
                _stopReason = ex.Message;
            }
            finally
            {
                _done.TrySetResult(buckets);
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
