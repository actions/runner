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

        // Null when sampling never started (no counters source for this OS) or did not stop in time.
        Task<MachineStatsBuckets> StopAsync();
    }

    public sealed class MachineStatsSampler : RunnerService, IMachineStatsSampler
    {
        internal const int MaxConsecutiveReadFailures = 5;
        internal static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(5);

        private readonly TimeSpan _interval;
        private readonly TimeSpan _stopTimeout;
        private MachineCountersSource _source;
        private MachineStatsBuckets _buckets;
        private MachineCounters _prev;
        private bool _hasPrev;
        private bool _failed;
        private CancellationTokenSource _cts;
        private TaskCompletionSource _loopExited;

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

        // A server "false" is a kill switch. Otherwise the most specific setting wins: the workflow env,
        // then the repository or organization variable, then the runner env. A server "true" is only the default.
        public static bool IsEnabled(bool? serverFlag, string workflowEnvValue, string varsValue, string runnerEnvValue)
        {
            if (serverFlag == false)
            {
                return false;
            }

            return ParseBoolean(workflowEnvValue) ?? ParseBoolean(varsValue) ?? ParseBoolean(runnerEnvValue) ?? serverFlag ?? false;
        }

        public static bool IsInContainer()
        {
            return File.Exists("/.dockerenv")
                || File.Exists("/run/.containerenv")
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST"));
        }

        public void Start()
        {
            if (_loopExited != null)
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
            _loopExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Capture();

            // Blocks in the kernel between reads. A thread pool timer costs far more CPU per
            // wake, because idle pool workers spin before they sleep.
            var token = _cts.Token;
            var thread = new Thread(() => SampleLoop(token));
            thread.IsBackground = true;
            thread.Name = "MachineStatsSampler";
            thread.Start();
        }

        public async Task<MachineStatsBuckets> StopAsync()
        {
            if (_loopExited == null)
            {
                return null;
            }

            _cts.Cancel();
            var exited = _loopExited.Task;
            if (await Task.WhenAny(exited, Task.Delay(_stopTimeout)).ConfigureAwait(false) != exited)
            {
                Trace.Info("Machine stats sampling did not stop in time.");
                return null;
            }

            _cts.Dispose();
            _loopExited = null;

            if (!_failed)
            {
                Capture();
            }
            return _buckets;
        }

        private void SampleLoop(CancellationToken token)
        {
            try
            {
                int failures = 0;
                while (!_failed && !token.WaitHandle.WaitOne(_interval))
                {
                    failures = Capture() ? 0 : failures + 1;
                    if (failures >= MaxConsecutiveReadFailures)
                    {
                        Trace.Info($"Machine stats sampling stopped after {failures} failed reads.");
                        _failed = true;
                    }
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                try
                {
                    Trace.Info($"Machine stats sampling stopped: {ex.Message}");
                }
                catch
                {
                    // An exception that leaves a dedicated thread ends the worker process.
                }
            }
            finally
            {
                _loopExited.TrySetResult();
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
