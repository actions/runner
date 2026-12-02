using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using GitHub.DistributedTask.Pipelines;
using GitHub.DistributedTask.WebApi;
using GitHub.Services.Common;
using GitHub.Services.OAuth;
using GitHub.Services.WebApi;
using Sdk.RSWebApi.Contracts;
using Sdk.WebApi.WebApi;

namespace GitHub.Actions.RunService.WebApi
{
    public class BrokerHttpClient : RawHttpClientBase
    {
        private ClientWebSocket _messageWebSocket;
        private Channel<TaskAgentMessage> _messageReadBuffer;
        private Task _messageWebSocketReadingTask;
        private CancellationTokenSource _messageSocketCancellation;

        public BrokerHttpClient(
            Uri baseUrl,
            VssOAuthCredential credentials)
            : base(baseUrl, credentials)
        {
        }

        public BrokerHttpClient(
            Uri baseUrl,
            VssOAuthCredential credentials,
            RawClientHttpRequestSettings settings)
            : base(baseUrl, credentials, settings)
        {
        }

        public BrokerHttpClient(
            Uri baseUrl,
            VssOAuthCredential credentials,
            params DelegatingHandler[] handlers)
            : base(baseUrl, credentials, handlers)
        {
        }

        public BrokerHttpClient(
            Uri baseUrl,
            VssOAuthCredential credentials,
            RawClientHttpRequestSettings settings,
            params DelegatingHandler[] handlers)
            : base(baseUrl, credentials, settings, handlers)
        {
        }

        public BrokerHttpClient(
            Uri baseUrl,
            HttpMessageHandler pipeline,
            Boolean disposeHandler)
            : base(baseUrl, pipeline, disposeHandler)
        {
        }

        public async Task<TaskAgentMessage> GetRunnerMessageAsync(
            Guid? sessionId,
            string runnerVersion,
            TaskAgentStatus? status,
            string os = null,
            string architecture = null,
            bool? disableUpdate = null,
            CancellationToken cancellationToken = default
        )
        {
            var requestUri = new Uri(Client.BaseAddress, "message");

            List<KeyValuePair<string, string>> queryParams = new List<KeyValuePair<string, string>>();

            if (sessionId != null)
            {
                queryParams.Add("sessionId", sessionId.Value.ToString());
            }

            if (status != null)
            {
                queryParams.Add("status", status.Value.ToString());
            }

            if (runnerVersion != null)
            {
                queryParams.Add("runnerVersion", runnerVersion);
            }

            if (os != null)
            {
                queryParams.Add("os", os);
            }

            if (architecture != null)
            {
                queryParams.Add("architecture", architecture);
            }

            if (disableUpdate != null)
            {
                queryParams.Add("disableUpdate", disableUpdate.Value.ToString().ToLower());
            }

            var result = await SendAsync<TaskAgentMessage>(
                new HttpMethod("GET"),
                requestUri: requestUri,
                queryParameters: queryParams,
                readErrorBody: true,
                cancellationToken: cancellationToken);

            if (result.IsSuccess)
            {
                return result.Value;
            }

            var messageError = GetMessageErrorException(result.ErrorBody);
            if (messageError != null)
            {
                throw messageError;
            }

            throw new Exception($"Failed to get job message. Request to {requestUri} failed with status: {result.StatusCode}. Error message {result.Error}");
        }

        public async Task<TaskAgentSession> CreateSessionAsync(
           TaskAgentSession session,
           CancellationToken cancellationToken = default)
        {
            DisposeMessageSocket();
            var requestUri = new Uri(Client.BaseAddress, "session");
            var requestContent = new ObjectContent<TaskAgentSession>(session, new VssJsonMediaTypeFormatter(true));

            var result = await SendAsync<TaskAgentSession>(
                new HttpMethod("POST"),
                requestUri: requestUri,
                content: requestContent,
                cancellationToken: cancellationToken);

            if (result.IsSuccess)
            {
                return result.Value;
            }

            if (result.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new AccessDeniedException(result.Error);
            }

            if (result.StatusCode == HttpStatusCode.Conflict)
            {
                throw new TaskAgentSessionConflictException(result.Error);
            }

            throw new Exception($"Failed to create broker session: {result.Error}");
        }

        // Temporary probe: validates websocket connectivity to the broker listener
        // using the same authenticated pipeline (Client) as other broker calls.
        // Client.BaseAddress is the full probe URL (including the .sock path)
        // sent down by run-service.
        public async Task<ClientWebSocket> ConnectRunnerLongPollWebSocketAsync(
            CancellationToken cancellationToken = default)
        {
            var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(Client.BaseAddress, Client, cancellationToken);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            return socket;
        }

        public async Task DeleteSessionAsync(
            Guid sessionId,
            CancellationToken cancellationToken = default)
        {
            var requestUri = new Uri(Client.BaseAddress, $"session");
            var queryParams = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("sessionId", sessionId.ToString()),
            };

            var result = await SendAsync<object>(
                new HttpMethod("DELETE"),
                requestUri: requestUri,
                queryParameters: queryParams,
                cancellationToken: cancellationToken);

            if (result.IsSuccess)
            {
                DisposeMessageSocket();
                return;
            }

            throw new Exception($"Failed to delete broker session: {result.Error}");
        }

        public async Task AcknowledgeRunnerRequestAsync(
            string runnerRequestId,
            Guid? sessionId,
            string runnerVersion,
            TaskAgentStatus? status,
            string os = null,
            string architecture = null,
            CancellationToken cancellationToken = default)
        {
            // URL
            var requestUri = new Uri(Client.BaseAddress, "acknowledge");

            // Query parameters
            List<KeyValuePair<string, string>> queryParams = new List<KeyValuePair<string, string>>();
            if (sessionId != null)
            {
                queryParams.Add("sessionId", sessionId.Value.ToString());
            }
            if (status != null)
            {
                queryParams.Add("status", status.Value.ToString());
            }
            if (runnerVersion != null)
            {
                queryParams.Add("runnerVersion", runnerVersion);
            }
            if (os != null)
            {
                queryParams.Add("os", os);
            }
            if (architecture != null)
            {
                queryParams.Add("architecture", architecture);
            }

            // Body
            var payload = new Dictionary<string, string>
            {
                ["runnerRequestId"] = runnerRequestId,
            };
            var requestContent = new ObjectContent<Dictionary<string, string>>(payload, new VssJsonMediaTypeFormatter(true));

            // POST
            var result = await SendAsync<object>(
                new HttpMethod("POST"),
                requestUri: requestUri,
                queryParameters: queryParams,
                content: requestContent,
                readErrorBody: true,
                cancellationToken: cancellationToken);

            if (result.IsSuccess)
            {
                return;
            }

            if (TryParseErrorBody(result.ErrorBody, out BrokerError brokerError))
            {
                switch (brokerError.ErrorKind)
                {
                    case BrokerErrorKind.AcknowledgeJobNotFound:
                        throw new RunnerRequestJobNotFoundException(brokerError.Message);
                    case BrokerErrorKind.RunnerNotFound:
                        throw new RunnerNotFoundException(brokerError.Message);
                }
            }

            throw new Exception($"Failed to acknowledge runner request. Request to {requestUri} failed with status: {result.StatusCode}. Error message {result.Error}");
        }

        // Queue messages are delivered over the message websocket but acknowledged over HTTP.
        // A repeated acknowledgment of an already removed message also succeeds.
        public async Task AcknowledgeQueueMessageAsync(
            long messageId,
            Guid sessionId,
            CancellationToken cancellationToken = default)
        {
            var requestUri = new Uri(Client.BaseAddress, $"message/{messageId.ToString(CultureInfo.InvariantCulture)}");
            var queryParams = new List<KeyValuePair<string, string>>
            {
                new("sessionId", sessionId.ToString()),
            };
            var result = await SendAsync<object>(
                HttpMethod.Delete,
                requestUri: requestUri,
                queryParameters: queryParams,
                readErrorBody: true,
                cancellationToken: cancellationToken);

            if (result.IsSuccess)
            {
                return;
            }

            var error = GetMessageErrorException(result.ErrorBody);
            if (error != null)
            {
                throw error;
            }

            throw new Exception($"Failed to acknowledge queue message. Request to {requestUri} failed with status: {result.StatusCode}. Error message {result.Error}");
        }

        public async Task<TaskAgentMessage> GetRunnerMessageViaWebSocketAsync(
            Guid sessionId,
            string runnerVersion,
            TaskAgentStatus status,
            string os,
            string architecture,
            bool disableUpdate,
            long? lastMessageId = null,
            CancellationToken cancellationToken = default)
        {
            TaskAgentMessage message = null;
            try
            {
                if (_messageWebSocket == null)
                {
                    _messageWebSocket = await ConnectMessageWebSocketAsync(sessionId, runnerVersion, status, os, architecture, disableUpdate, lastMessageId, cancellationToken);
                    _messageReadBuffer = Channel.CreateBounded<TaskAgentMessage>(new BoundedChannelOptions(1024)
                    {
                        SingleReader = true,
                        SingleWriter = true,
                        FullMode = BoundedChannelFullMode.DropOldest,
                    });
                    _messageSocketCancellation = new CancellationTokenSource();
                    _messageWebSocketReadingTask = ReadMessageSocketAsync(_messageWebSocket, _messageReadBuffer.Writer, _messageSocketCancellation.Token);
                }

                // Drain buffered messages before surfacing a close/failure; their IDs must reach the listener's receipt cursor.
                if (await _messageReadBuffer.Reader.WaitToReadAsync(cancellationToken))
                {
                    _messageReadBuffer.Reader.TryRead(out message);
                }

                return message;
            }
            finally
            {
                // No message means the socket closed, failed or the call was cancelled; discard it.
                if (message == null)
                {
                    DisposeMessageSocket();
                }
            }
        }

        private void DisposeMessageSocket()
        {
            _messageSocketCancellation?.Cancel();
            _messageWebSocket?.Abort();
            _messageSocketCancellation?.Dispose();
            _messageSocketCancellation = null;
            _messageWebSocket = null;
            _messageReadBuffer = null;
        }

        private static async Task ReadMessageSocketAsync(ClientWebSocket socket, ChannelWriter<TaskAgentMessage> messages, CancellationToken cancellationToken)
        {
            Exception failure = null;
            try
            {
                var buffer = new byte[16 * 1024];
                using var payload = new MemoryStream();
                while (true)
                {
                    var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        var closeStatus = result.CloseStatus ?? WebSocketCloseStatus.Empty;
                        // Status 1005 is valid to receive but not to send.
                        await CloseMessageWebSocketAsync(socket, closeStatus == WebSocketCloseStatus.Empty ? WebSocketCloseStatus.NormalClosure : closeStatus, null);
                        switch (closeStatus)
                        {
                            case WebSocketCloseStatus.NormalClosure:
                            case WebSocketCloseStatus.EndpointUnavailable:
                                return;
                            case WebSocketCloseStatus.ProtocolError:
                            case WebSocketCloseStatus.InvalidMessageType:
                            case WebSocketCloseStatus.InvalidPayloadData:
                            case WebSocketCloseStatus.PolicyViolation:
                            case WebSocketCloseStatus.MessageTooBig:
                                // Protocol or data errors reported by the server are not transport failures.
                                throw new InvalidDataException($"Message websocket closed by server with protocol status '{closeStatus}': {result.CloseStatusDescription}");
                            default:
                                throw new WebSocketException($"Message websocket closed by server with status '{closeStatus}': {result.CloseStatusDescription}");
                        }
                    }

                    if (result.MessageType != WebSocketMessageType.Text)
                    {
                        await CloseMessageWebSocketAsync(socket, WebSocketCloseStatus.InvalidMessageType, "Expected a text message.");
                        throw new InvalidDataException("Message websocket received a non-text message.");
                    }

                    if (payload.Length + result.Count > MaxMessageWebSocketPayloadBytes)
                    {
                        await CloseMessageWebSocketAsync(socket, WebSocketCloseStatus.MessageTooBig, "Message is too large.");
                        throw new InvalidDataException($"Message websocket payload exceeded {MaxMessageWebSocketPayloadBytes} bytes.");
                    }

                    payload.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage)
                    {
                        continue;
                    }

                    var message = JsonUtility.FromString<TaskAgentMessage>(Encoding.UTF8.GetString(payload.GetBuffer(), 0, (int)payload.Length));
                    // Orderly disconnects use a Close frame, so a null message is malformed data.
                    if (message == null)
                    {
                        await CloseMessageWebSocketAsync(socket, WebSocketCloseStatus.InvalidPayloadData, "Message is null.");
                        throw new InvalidDataException("Message websocket received a null message.");
                    }

                    // Never wait for buffer space: a receive must stay outstanding so server PINGs keep getting PONGs.
                    // On overflow, close instead of blocking. The caller's receipt cursor never covered the
                    // undelivered messages, so the server replays them after reconnect.
                    if (!messages.TryWrite(message))
                    {
                        await CloseMessageWebSocketAsync(socket, WebSocketCloseStatus.NormalClosure, "Runner message buffer is full.");
                        break;
                    }

                    payload.SetLength(0);
                }
            }
            catch (Exception ex)
            {
                // The foreground receive observes this failure after draining messages, keeping reconnect policy in BrokerServer.
                failure = ex;
            }
            finally
            {
                messages.TryComplete(failure);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeMessageSocket();
            }

            base.Dispose(disposing);
        }

        private async Task<ClientWebSocket> ConnectMessageWebSocketAsync(
            Guid sessionId,
            string runnerVersion,
            TaskAgentStatus status,
            string os,
            string architecture,
            bool disableUpdate,
            long? lastMessageId = null,
            CancellationToken cancellationToken = default)
        {
            var queryParams = new List<KeyValuePair<string, string>>
            {
                new("sessionId", sessionId.ToString()),
                new("status", status.ToString()),
                new("runnerVersion", runnerVersion),
                new("os", os),
                new("architecture", architecture),
                new("disableUpdate", disableUpdate.ToString().ToLower()),
            };
            if (lastMessageId.HasValue)
            {
                queryParams.Add(new("lastMessageId", lastMessageId.Value.ToString(CultureInfo.InvariantCulture)));
            }
            var requestUri = new UriBuilder(new Uri(Client.BaseAddress, "message/websocket").AppendQuery(queryParams));
            requestUri.Scheme = requestUri.Scheme == Uri.UriSchemeHttp ? "ws" : "wss";

            var connectionCreated = false;
            var socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            // This controls the ping/pong connection check across the websocket.
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            try
            {
                await socket.ConnectAsync(requestUri.Uri, Client, cancellationToken);
                connectionCreated = true;
                return socket;
            }
            catch (WebSocketException ex)
            {
                var statusCode = socket.HttpStatusCode;
                var headers = socket.HttpResponseHeaders;

                // ClientWebSocket exposes only the status and headers of a rejected upgrade, so the broker
                // sends the error kind in a header; recognized kinds take precedence over HTTP status.
                string errorKind = null;
                if (headers != null && headers.TryGetValue(BrokerErrorKindHeader, out var values))
                {
                    errorKind = values.FirstOrDefault();
                }

                var messageError = GetMessageErrorException(errorKind, $"Message websocket connection was rejected with status {(int)statusCode}.");
                if (messageError != null)
                {
                    throw messageError;
                }

                if (statusCode == HttpStatusCode.Unauthorized)
                {
                    throw new VssUnauthorizedException($"Message websocket connection was unauthorized. {ex.Message}");
                }
                else if (statusCode == HttpStatusCode.Forbidden)
                {
                    throw new AccessDeniedException($"Message websocket connection was denied. {ex.Message}");
                }

                throw;
            }
            finally
            {
                if (!connectionCreated)
                {
                    socket.Abort();
                }
            }
        }

        // Best effort: the socket is discarded afterwards either way, so a failed close never changes the outcome.
        private static async Task CloseMessageWebSocketAsync(ClientWebSocket socket, WebSocketCloseStatus status, string description)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await socket.CloseOutputAsync(status, description, timeout.Token);
            }
            catch (Exception ex) when (ex is WebSocketException || ex is OperationCanceledException || ex is ObjectDisposedException)
            {
            }
        }

        private const int MaxMessageWebSocketPayloadBytes = 1024 * 1024;
        private const string BrokerErrorKindHeader = "X-Broker-Error-Kind";

        private static bool TryParseErrorBody(string errorBody, out BrokerError error)
        {
            if (!string.IsNullOrEmpty(errorBody))
            {
                try
                {
                    error = JsonUtility.FromString<BrokerError>(errorBody);
                    if (error?.Source == "actions-broker-listener")
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                }
            }

            error = null;
            return false;
        }

        private static Exception GetMessageErrorException(string errorBody)
        {
            return TryParseErrorBody(errorBody, out BrokerError error) ? GetMessageErrorException(error.ErrorKind, error.Message) : null;
        }

        private static Exception GetMessageErrorException(string errorKind, string message)
        {
            return errorKind switch
            {
                BrokerErrorKind.RunnerNotFound => new RunnerNotFoundException(message),
                BrokerErrorKind.RunnerVersionTooOld => new AccessDeniedException(message) { ErrorCode = 1 },
                BrokerErrorKind.HostedRunnerDeprovisioned => new HostedRunnerDeprovisionedException(message),
                BrokerErrorKind.RunnerSessionInvalid => new TaskAgentSessionExpiredException(message),
                _ => null,
            };
        }
    }
}
