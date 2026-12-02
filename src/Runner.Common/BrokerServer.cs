using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Actions.RunService.WebApi;
using GitHub.DistributedTask.Pipelines;
using GitHub.DistributedTask.WebApi;
using GitHub.Runner.Sdk;
using GitHub.Services.Common;
using GitHub.Services.WebApi;
using Sdk.RSWebApi.Contracts;
using Sdk.WebApi.WebApi.RawClient;

namespace GitHub.Runner.Common
{
    [ServiceLocator(Default = typeof(BrokerServer))]
    public interface IBrokerServer : IRunnerService
    {
        Task ConnectAsync(Uri serverUrl, VssCredentials credentials);

        Task<TaskAgentSession> CreateSessionAsync(TaskAgentSession session, CancellationToken cancellationToken);
        Task DeleteSessionAsync(Guid sessionId, CancellationToken cancellationToken);

        Task<TaskAgentMessage> GetRunnerMessageAsync(Guid sessionId, TaskAgentStatus status, string version, string os, string architecture, bool disableUpdate, long? lastMessageId = null, bool useWebSocket = false, CancellationToken token = default);
        Task DeleteRunnerMessageAsync(Guid sessionId, long messageId);

        Task AcknowledgeRunnerRequestAsync(string runnerRequestId, Guid? sessionId, TaskAgentStatus status, string version, string os, string architecture, CancellationToken token);

        Task UpdateConnectionIfNeeded(Uri serverUri, VssCredentials credentials);

        Task ForceRefreshConnection(VssCredentials credentials);

        // Temporary probe: holds/reconnects a websocket to the broker listener until cancelled.
        Task<BrokerWebSocketProbeResult> RunLongPollWebSocketProbeAsync(CancellationToken cancellationToken);
    }

    public sealed class BrokerServer : RunnerService, IBrokerServer
    {
        private bool _hasConnection;
        private Uri _brokerUri;
        private RawConnection _connection;
        private BrokerHttpClient _brokerHttpClient;
        private bool _useWebSocketMessageQueue;
        private readonly Stopwatch _messageSocketLifetime = new();

        // Message websocket outage tracking.
        private readonly Stopwatch _webSocketOutage = new();
        private int _webSocketFailures;

        private static readonly TimeSpan MinDelayForWebSocketReconnect = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan MaxDelayForWebSocketReconnect = TimeSpan.FromSeconds(300);
        private static readonly TimeSpan HealthyMessageSocketLifetime = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan MessageWebSocketFallbackOutage = TimeSpan.FromMinutes(3);
        private const int MessageWebSocketFallbackFailures = 4;

        public async Task ConnectAsync(Uri serverUri, VssCredentials credentials)
        {
            Trace.Entering();
            _brokerUri = serverUri;
            _brokerHttpClient?.Dispose();
            EndMessageSocket();

            _connection = VssUtil.CreateRawConnection(serverUri, credentials);
            _brokerHttpClient = await _connection.GetClientAsync<BrokerHttpClient>();
            _hasConnection = true;
        }

        private void CheckConnection()
        {
            if (!_hasConnection)
            {
                throw new InvalidOperationException($"SetConnection");
            }
        }

        public async Task<TaskAgentSession> CreateSessionAsync(TaskAgentSession session, CancellationToken cancellationToken)
        {
            CheckConnection();
            ResetMessageTransport();
            var brokerSession = await _brokerHttpClient.CreateSessionAsync(session, cancellationToken);
            _useWebSocketMessageQueue = brokerSession.UseWebsocket;
            return brokerSession;
        }

        public async Task<TaskAgentMessage> GetRunnerMessageAsync(Guid sessionId, TaskAgentStatus status, string version, string os, string architecture, bool disableUpdate, long? lastMessageId = null, bool useWebSocket = false, CancellationToken cancellationToken = default)
        {
            CheckConnection();
            if (!useWebSocket)
            {
                return await RetryRequest<TaskAgentMessage>(
                async () => await _brokerHttpClient.GetRunnerMessageAsync(sessionId, version, status, os, architecture, disableUpdate, cancellationToken), cancellationToken, shouldRetry: ShouldRetryException);
            }

            try
            {
                if (!_messageSocketLifetime.IsRunning)
                {
                    _messageSocketLifetime.Start();
                    Trace.Info($"Connecting message websocket with status '{status}'.");
                }

                var message = await _brokerHttpClient.GetRunnerMessageViaWebSocketAsync(sessionId, version, status, os, architecture, disableUpdate, lastMessageId, cancellationToken);
                if (message != null)
                {
                    return message;
                }

                // A server close is a normal rotation only after the socket proved healthy; an early close counts as a transport failure.
                var socketLifetime = _messageSocketLifetime.Elapsed;
                if (socketLifetime < HealthyMessageSocketLifetime)
                {
                    throw new WebSocketException($"Message websocket closed by server after {socketLifetime.TotalSeconds:0.#} seconds.");
                }

                EndMessageSocket();
                Trace.Info($"Message websocket closed by server after {socketLifetime.TotalSeconds:0.#} seconds, reconnecting.");
                return null;
            }
            catch (Exception ex)
            {
                // BrokerHttpClient has already discarded the socket.
                EndMessageSocket();
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsMessageWebSocketTransportFailure(ex))
                {
                    throw;
                }

                RecordMessageWebSocketFailure(ex);
                // The listener owns connection refresh and backoff, just as it does for HTTP poll failures.
                throw;
            }
        }

        private void RecordMessageWebSocketFailure(Exception ex)
        {
            if (!_webSocketOutage.IsRunning)
            {
                _webSocketOutage.Restart();
            }

            _webSocketFailures++;
            Trace.Info($"Message websocket transport failure {_webSocketFailures} after {_webSocketOutage.Elapsed.TotalSeconds:0.#} seconds of outage.");
            Trace.Error(ex);

            if (_webSocketOutage.Elapsed >= MessageWebSocketFallbackOutage && _webSocketFailures >= MessageWebSocketFallbackFailures)
            {
                throw new MessageWebSocketUnavailableException($"Message websocket unavailable for {_webSocketOutage.Elapsed.TotalSeconds:0} seconds ({_webSocketFailures} failures); recreate the session without websocket delivery.", ex);
            }
        }

        private static bool IsMessageWebSocketTransportFailure(Exception ex)
        {
            return ex is WebSocketException ||
                ex is OperationCanceledException ||
                ex is System.IO.IOException ||
                ex is System.Net.Http.HttpRequestException ||
                ex is System.Net.Sockets.SocketException;
        }

        private void ResetMessageTransport()
        {
            _useWebSocketMessageQueue = false;
            _messageSocketLifetime.Reset();
            _webSocketOutage.Reset();
            _webSocketFailures = 0;
        }

        // Only a socket that stayed open for HealthyMessageSocketLifetime ends an outage.
        private void EndMessageSocket()
        {
            if (_messageSocketLifetime.Elapsed >= HealthyMessageSocketLifetime)
            {
                _webSocketOutage.Reset();
                _webSocketFailures = 0;
            }

            _messageSocketLifetime.Reset();
        }

        public async Task AcknowledgeRunnerRequestAsync(string runnerRequestId, Guid? sessionId, TaskAgentStatus status, string version, string os, string architecture, CancellationToken cancellationToken)
        {
            CheckConnection();

            // No retries
            await _brokerHttpClient.AcknowledgeRunnerRequestAsync(runnerRequestId, sessionId, version, status, os, architecture, cancellationToken);
        }

        public async Task DeleteRunnerMessageAsync(Guid sessionId, long messageId)
        {
            if (!_useWebSocketMessageQueue)
            {
                return;
            }

            CheckConnection();
            await _brokerHttpClient.AcknowledgeQueueMessageAsync(messageId, sessionId);
        }

        public async Task<BrokerWebSocketProbeResult> RunLongPollWebSocketProbeAsync(CancellationToken cancellationToken)
        {
            CheckConnection();

            var result = new BrokerWebSocketProbeResult();
            var stopwatch = Stopwatch.StartNew();

            while (!cancellationToken.IsCancellationRequested)
            {
                var (socket, connectEx) = await ConnectWebSocketAsync(cancellationToken);
                if (socket == null)
                {
                    var errorMsg = connectEx.InnerException?.Message ?? connectEx.Message;
                    if (!result.Errors.Contains(errorMsg))
                    {
                        result.Errors.Add(errorMsg);
                    }

                    result.ConnectFailures++;
                    result.LastCloseReason = "connect_failed";

                    var delay = BackoffTimerHelper.GetRandomBackoff(MinDelayForWebSocketReconnect, MaxDelayForWebSocketReconnect);
                    try
                    {
                        await Task.Delay(delay, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    continue;
                }

                result.Connected = true;
                result.ConnectCount++;

                using (socket)
                {
                    var buffer = new byte[4096];
                    try
                    {
                        while (socket.State == WebSocketState.Open)
                        {
                            var receiveResult = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                            if (receiveResult.MessageType == WebSocketMessageType.Close)
                            {
                                result.LastCloseReason = $"server_closed:{receiveResult.CloseStatus}:{receiveResult.CloseStatusDescription}";
                                Trace.Info($"Runner websocket closed by server. CloseStatus: {receiveResult.CloseStatus}, Description: {receiveResult.CloseStatusDescription}");
                                await socket.CloseOutputAsync(receiveResult.CloseStatus.Value, "Closing websocket", cancellationToken);
                                break;
                            }

                            result.PingsReceived++;
                            Trace.Info($"Runner websocket received a ping: " + $"{Encoding.UTF8.GetString(buffer, 0, receiveResult.Count)}");

                            if (receiveResult.MessageType == WebSocketMessageType.Text)
                            {
                                await socket.SendAsync(
                                    new ArraySegment<byte>(buffer, 0, receiveResult.Count),
                                    receiveResult.MessageType,
                                    receiveResult.EndOfMessage,
                                    cancellationToken);
                                Trace.Info($"Runner replied via websocket with: " + $"{Encoding.UTF8.GetString(buffer, 0, receiveResult.Count)}");
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        result.LastCloseReason = "job_completed";
                    }
                    catch (Exception ex)
                    {
                        Trace.Info("Exception caught while holding runner websocket, will reconnect.");
                        Trace.Error(ex);
                        var errorMsg = ex.InnerException?.Message ?? ex.Message;
                        if (!result.Errors.Contains(errorMsg))
                        {
                            result.Errors.Add(errorMsg);
                        }
                        result.LastCloseReason = "error";
                    }

                    if (socket.State == WebSocketState.Open)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing websocket", CancellationToken.None);
                    }
                }
            }

            stopwatch.Stop();
            result.TotalDurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        private async Task<(ClientWebSocket Socket, Exception Error)> ConnectWebSocketAsync(CancellationToken cancellationToken)
        {
            try
            {
                Trace.Info("Attempting to start runner websocket client.");
                var socket = await _brokerHttpClient.ConnectRunnerLongPollWebSocketAsync(cancellationToken);
                Trace.Info("Successfully started runner websocket client.");
                return (socket, null);
            }
            catch (Exception ex)
            {
                Trace.Info("Exception caught during runner websocket connect, will retry.");
                Trace.Error(ex);
                return (null, ex);
            }
        }

        public async Task DeleteSessionAsync(Guid sessionId, CancellationToken cancellationToken)
        {
            CheckConnection();
            await _brokerHttpClient.DeleteSessionAsync(sessionId, cancellationToken);
            ResetMessageTransport();
        }

        public Task UpdateConnectionIfNeeded(Uri serverUri, VssCredentials credentials)
        {
            if (_brokerUri != serverUri || !_hasConnection)
            {
                return ConnectAsync(serverUri, credentials);
            }

            return Task.CompletedTask;
        }

        public Task ForceRefreshConnection(VssCredentials credentials)
        {
            if (!string.IsNullOrEmpty(_brokerUri?.AbsoluteUri))
            {
                return ConnectAsync(_brokerUri, credentials);
            }

            return Task.CompletedTask;
        }

        public bool ShouldRetryException(Exception ex)
        {
            if (ex is AccessDeniedException || ex is VssUnauthorizedException || ex is RunnerNotFoundException || ex is HostedRunnerDeprovisionedException || ex is TaskAgentSessionExpiredException)
            {
                return false;
            }

            return true;
        }
    }
}
