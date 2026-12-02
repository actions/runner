using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using GitHub.Actions.RunService.WebApi;
using GitHub.DistributedTask.WebApi;
using GitHub.Services.WebApi;
using Xunit;

namespace GitHub.Runner.Common.Tests.Listener
{
    public sealed class BrokerServerL0
    {
        [Fact]
        public async Task TransientWebSocketFailurePropagatesAfterOneAttemptWithoutBackoff()
        {
            using var tc = new TestHostContext(this);
            var handler = new FallbackHandler();
            using var client = new BrokerHttpClient(new Uri("https://broker.example/"), handler, disposeHandler: true);
            var server = new BrokerServer();
            server.Initialize(tc);
            SetField(server, "_brokerHttpClient", client);
            SetField(server, "_hasConnection", true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var delays = new List<TimeSpan>();
            tc.Delaying += (_, args) =>
            {
                delays.Add(args.Delay);
            };

            var receive = server.GetRunnerMessageAsync(Guid.NewGuid(), TaskAgentStatus.Online, "2.0.0", "linux", "x64",
                false, 42, true, timeout.Token);
            await Assert.ThrowsAsync<WebSocketException>(() => receive);

            Assert.Equal(1, handler.WebSocketAttempts);
            Assert.Equal(0, handler.LegacyPolls);
            Assert.Equal(1, GetField(server, "_webSocketFailures"));
            Assert.Empty(delays);
            Assert.False(((Stopwatch)GetField(server, "_messageSocketLifetime")).IsRunning);

            var outage = (Stopwatch)GetField(server, "_webSocketOutage");
            Assert.True(outage.IsRunning);
            var elapsed = outage.Elapsed;
            await server.ConnectAsync(new Uri("https://broker.example/"), new GitHub.Services.Common.VssCredentials());
            using var refreshedClient = (BrokerHttpClient)GetField(server, "_brokerHttpClient");
            Assert.Equal(1, GetField(server, "_webSocketFailures"));
            Assert.True(outage.IsRunning);
            Assert.True(outage.Elapsed >= elapsed);
        }

        [Fact]
        public async Task SustainedWebSocketOutageRequiresSessionRecreationWithoutInlineLegacyPolling()
        {
            using var tc = new TestHostContext(this);
            var sessionId = Guid.NewGuid();
            var handler = new FallbackHandler();
            using var client = new BrokerHttpClient(new Uri("https://broker.example/"), handler, disposeHandler: true);
            var server = new BrokerServer();
            server.Initialize(tc);
            SetField(server, "_brokerHttpClient", client);
            SetField(server, "_hasConnection", true);
            SetField(server, "_useWebSocketMessageQueue", true);

            // Three earlier failures over a three-minute outage; the next failure reaches the fallback threshold.
            SetField(server, "_webSocketFailures", 3);
            var outage = (Stopwatch)GetField(server, "_webSocketOutage");
            outage.Start();
            typeof(Stopwatch).GetField("_elapsed", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(outage, (long)(TimeSpan.FromMinutes(3).TotalSeconds * Stopwatch.Frequency));

            await Assert.ThrowsAsync<MessageWebSocketUnavailableException>(() =>
                server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, 42, true, CancellationToken.None));
            Assert.True((bool)GetField(server, "_useWebSocketMessageQueue"));
            Assert.Equal(1, handler.WebSocketAttempts);
            Assert.Equal(0, handler.LegacyPolls);
            Assert.False(((Stopwatch)GetField(server, "_messageSocketLifetime")).IsRunning);

            // The caller's useWebSocket argument, not the negotiated flag, selects the receive path.
            Assert.Equal(42, (await server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, 42, false, CancellationToken.None)).MessageId);
            Assert.Equal(1, handler.LegacyPolls);

            var legacySession = await server.CreateSessionAsync(new TaskAgentSession { UseWebsocket = false }, CancellationToken.None);
            Assert.False((bool)GetField(server, "_useWebSocketMessageQueue"));
            var message = await server.GetRunnerMessageAsync(legacySession.SessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, 42, false, CancellationToken.None);
            Assert.Equal(42, message.MessageId);
            // The handler rejects DELETE, so this verifies that the legacy session does not queue-ACK.
            await server.DeleteRunnerMessageAsync(legacySession.SessionId, message.MessageId);
            Assert.Equal(1, handler.WebSocketAttempts);
            Assert.Equal(2, handler.LegacyPolls);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public async Task CreateSessionUsesServerReturnedWebSocketFlag(bool requested, bool returned)
        {
            using var tc = new TestHostContext(this);
            var handler = new WebSocketHandler { ReturnUseWebsocket = returned };
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            var server = new BrokerServer();
            server.Initialize(tc);
            SetField(server, "_brokerHttpClient", client);
            SetField(server, "_hasConnection", true);

            await server.CreateSessionAsync(new TaskAgentSession { UseWebsocket = requested }, CancellationToken.None);

            Assert.Equal(returned, (bool)GetField(server, "_useWebSocketMessageQueue"));
        }

        [Fact]
        public async Task WebSocketSendsCallerHintOnlyForNewSocketsAndAcknowledgesWhileQueueEnabled()
        {
            using var tc = new TestHostContext(this);
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            var server = new BrokerServer();
            server.Initialize(tc);
            SetField(server, "_brokerHttpClient", client);
            SetField(server, "_hasConnection", true);
            var sessionId = (await server.CreateSessionAsync(new TaskAgentSession { UseWebsocket = true }, CancellationToken.None)).SessionId;
            Assert.True((bool)GetField(server, "_useWebSocketMessageQueue"));

            var receive = ReceiveAsync(server, sessionId);
            var socket = await handler.NextSocketAsync();
            Assert.Null(handler.LastMessageIds[0]);
            await SendAsync(socket, 5, "RunnerJobRequest");
            var job = await receive;
            Assert.Equal(5, job.MessageId);
            await server.DeleteRunnerMessageAsync(sessionId, job.MessageId);
            Assert.Equal(new[] { 5L }, handler.Acknowledged.ToArray());

            // Reading from the existing socket ignores the caller's hint.
            receive = ReceiveAsync(server, sessionId, lastMessageId: 99);
            await SendAsync(socket, 3, "JobCancellation");
            var cancellation = await receive;
            Assert.Equal(3, cancellation.MessageId);
            Assert.Single(handler.LastMessageIds);

            handler.FailAcknowledgements = true;
            await Assert.ThrowsAnyAsync<Exception>(() => server.DeleteRunnerMessageAsync(sessionId, cancellation.MessageId));
            handler.FailAcknowledgements = false;

            // A cancelled receive replaces the socket; the next handshake uses the caller's hint.
            using (var cancelledReceive = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, 5, true, cancelledReceive.Token));
            }

            receive = ReceiveAsync(server, sessionId, lastMessageId: 5);
            socket = await handler.NextSocketAsync();
            Assert.Equal("5", handler.LastMessageIds[1]);
            await SendAsync(socket, 3, "JobCancellation");
            Assert.Equal(3, (await receive).MessageId);
            Assert.Equal(new[] { 5L }, handler.Acknowledged.ToArray());
            Assert.Equal(new[] { sessionId }, handler.AcknowledgedSessions.ToArray());
            await server.DeleteSessionAsync(sessionId, CancellationToken.None);
            Assert.False((bool)GetField(server, "_useWebSocketMessageQueue"));

            // No ACK once the session has been reset.
            await server.DeleteRunnerMessageAsync(sessionId, 3);
            Assert.Equal(new[] { 5L }, handler.Acknowledged.ToArray());
        }

        [Fact]
        public async Task EstablishedWebSocketHasNoRunnerLifetimeLimitAndHonorsCallerCancellation()
        {
            using var tc = new TestHostContext(this);
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            var server = new BrokerServer();
            server.Initialize(tc);
            SetField(server, "_brokerHttpClient", client);
            SetField(server, "_hasConnection", true);
            var sessionId = (await server.CreateSessionAsync(new TaskAgentSession { UseWebsocket = true }, CancellationToken.None)).SessionId;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var receive = ReceiveAsync(server, sessionId);
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            await receive;

            // Far past the server's rotation interval, the established socket is still used until the server closes it.
            var lifetime = (Stopwatch)GetField(server, "_messageSocketLifetime");
            typeof(Stopwatch).GetField("_elapsed", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(lifetime, (long)(TimeSpan.FromHours(1).TotalSeconds * Stopwatch.Frequency));
            receive = server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, 1, useWebSocket: true, cancellationToken: timeout.Token);
            await Task.Delay(200);
            Assert.False(receive.IsCompleted);
            await SendAsync(socket, 2, "RunnerJobRequest");
            Assert.Equal(2, (await receive).MessageId);
            Assert.True(lifetime.Elapsed >= TimeSpan.FromHours(1));
            Assert.Single(handler.LastMessageIds);
            Assert.Equal(0, GetField(server, "_webSocketFailures"));

            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            var error = await Record.ExceptionAsync(() => server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, 2,
                useWebSocket: true, cancellationToken: cancellation.Token).WaitAsync(timeout.Token));
            Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.Equal(0, GetField(server, "_webSocketFailures"));
            Assert.False(lifetime.IsRunning);

            await server.DeleteSessionAsync(sessionId, CancellationToken.None);
        }

        [Fact]
        public async Task WebSocketReaderAnswersTaggedPingsWhileConsumerIsPaused()
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var receiveCancellation = new CancellationTokenSource();
            var sessionId = Guid.NewGuid();
            var receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false,
                cancellationToken: receiveCancellation.Token);
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            Assert.Equal(1, (await receive.WaitAsync(timeout.Token)).MessageId);

            // The caller may dispose/cancel its per-call token while handling the returned message.
            receiveCancellation.Cancel();
            await handler.AssertPingReplyAsync("processing-job", timeout.Token);
            await SendAsync(socket, 2, "JobCancellation");
            await handler.AssertPingReplyAsync("buffered-cancel", timeout.Token);
            Assert.Empty(handler.Acknowledged);

            Assert.Equal(2, (await client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Busy, "linux", "x64", false,
                1, timeout.Token)).MessageId);
            await handler.AssertPingReplyAsync("resumed", timeout.Token);
            Assert.Single(handler.LastMessageIds);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WebSocketReaderBoundsHandoffAndDrainsMessagesBeforeReconnect(bool protocolFailure)
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sessionId = Guid.NewGuid();
            var receive = NextAsync();
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            Assert.Equal(1, (await receive).MessageId);
            for (long id = 2; id <= 4; id++)
            {
                await SendAsync(socket, id, "RunnerJobRequest");
            }
            await handler.AssertPingReplyAsync("buffered", timeout.Token);
            await socket.CloseOutputAsync(protocolFailure ? WebSocketCloseStatus.ProtocolError : WebSocketCloseStatus.NormalClosure,
                "rotate", timeout.Token);
            for (long id = 2; id <= 4; id++)
            {
                Assert.Equal(id, (await NextAsync()).MessageId);
            }

            if (protocolFailure)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => NextAsync());
            }
            else
            {
                Assert.Null(await NextAsync());
            }
            receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Busy, "linux", "x64", false,
                4, timeout.Token);
            socket = await handler.NextSocketAsync();
            Assert.Equal(new[] { null, "4" }, handler.LastMessageIds);
            Assert.Equal(new[] { "Online", "Busy" }, handler.Statuses);
            await SendAsync(socket, 5, "RunnerJobRequest");
            Assert.Equal(5, (await receive).MessageId);
            Assert.Empty(handler.Acknowledged);

            Task<TaskAgentMessage> NextAsync() => client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0",
                TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
        }

        [Fact]
        public async Task WebSocketReaderAnswersPingsWithFullBuffer()
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sessionId = Guid.NewGuid();
            const int capacity = 1024;
            var receive = NextAsync();
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            Assert.Equal(1, (await receive).MessageId);

            // The consumer stays paused while the buffer fills; a receive is still outstanding, so PINGs are answered.
            for (long id = 2; id <= capacity + 1; id++)
            {
                await SendAsync(socket, id, "RunnerJobRequest");
            }
            await handler.AssertPingReplyAsync("buffer-full", timeout.Token);
            var messages = (Channel<TaskAgentMessage>)typeof(BrokerHttpClient)
                .GetField("_messageReadBuffer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client);
            Assert.Equal(capacity, messages.Reader.Count);

            for (long id = 2; id <= capacity + 1; id++)
            {
                Assert.Equal(id, (await NextAsync()).MessageId);
            }
            Assert.Empty(handler.Acknowledged);

            Task<TaskAgentMessage> NextAsync() => client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0",
                TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
        }

        [Fact]
        public async Task WebSocketStatusCancellationReplaysUnreadMessagesUsingReceiptCursor()
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var statusCancellation = new CancellationTokenSource();
            var sessionId = Guid.NewGuid();
            var receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false,
                cancellationToken: timeout.Token);
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            Assert.Equal(1, (await receive).MessageId);
            await SendAsync(socket, 2, "JobCancellation");
            await handler.AssertPingReplyAsync("unread", timeout.Token);

            statusCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetRunnerMessageViaWebSocketAsync(
                sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, 1, statusCancellation.Token));
            receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Busy, "linux", "x64", false,
                1, timeout.Token);
            socket = await handler.NextSocketAsync();
            Assert.Equal(new[] { null, "1" }, handler.LastMessageIds);
            Assert.Equal(new[] { "Online", "Busy" }, handler.Statuses);
            // The server replays the unacknowledged message; prefetch never advanced the caller's cursor.
            await SendAsync(socket, 2, "JobCancellation");
            Assert.Equal(2, (await receive).MessageId);
            await handler.AssertPingReplyAsync("new-reader", timeout.Token);
            Assert.Empty(handler.Acknowledged);
        }

        [Fact]
        public async Task WebSocketEndpointReusesSocketAcrossSequentialMessages()
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sessionId = Guid.NewGuid();
            var receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false,
                cancellationToken: timeout.Token);
            var socket = await handler.NextSocketAsync();
            var json = Encoding.UTF8.GetBytes(JsonUtility.ToString(new TaskAgentMessage { MessageId = 1, MessageType = "RunnerJobRequest", Body = "fragmented" }));
            await socket.SendAsync(new ArraySegment<byte>(json, 0, 10), WebSocketMessageType.Text, false, timeout.Token);
            await socket.SendAsync(new ArraySegment<byte>(json, 10, json.Length - 10), WebSocketMessageType.Text, true, timeout.Token);
            Assert.Equal("fragmented", (await receive).Body);

            receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, 1,
                timeout.Token);
            await SendAsync(socket, 2, "JobCancellation");
            Assert.Equal(2, (await receive).MessageId);
            Assert.Single(handler.LastMessageIds);
            Assert.Null(handler.LastMessageIds[0]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WebSocketEndpointDisposesSocketOnCancellationAndClientDisposal(bool cancel)
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var sessionId = Guid.NewGuid();
            var receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: cancellation.Token);
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            await receive;

            var readerCancellation = ((CancellationTokenSource)typeof(BrokerHttpClient)
                .GetField("_messageSocketCancellation", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client)).Token;
            var reader = (Task)typeof(BrokerHttpClient)
                .GetField("_messageWebSocketReadingTask", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client);
            receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: cancellation.Token);
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receive.WaitAsync(timeout.Token));
                // Disposing the client socket also ends the background reader's connection.
                var oldSocketEnd = await Record.ExceptionAsync(async () =>
                    Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(new byte[256], timeout.Token)).MessageType));
                Assert.False(timeout.IsCancellationRequested);
                Assert.True(oldSocketEnd == null || oldSocketEnd is WebSocketException, oldSocketEnd?.ToString());
                receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, 1, timeout.Token);
                socket = await handler.NextSocketAsync();
                Assert.Equal("1", handler.LastMessageIds[1]);
                await SendAsync(socket, 2, "RunnerJobRequest");
                Assert.Equal(2, (await receive).MessageId);
            }
            else
            {
                // Dispose through the base type, as a RawConnection does for cached clients.
                ((global::Sdk.WebApi.WebApi.RawHttpClientBase)client).Dispose();
                var error = await Record.ExceptionAsync(() => receive.WaitAsync(timeout.Token));
                Assert.NotNull(error);
                Assert.IsNotType<TimeoutException>(error);
                Assert.False(timeout.IsCancellationRequested);
            }
            Assert.True(readerCancellation.IsCancellationRequested);
            await reader.WaitAsync(timeout.Token);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task WebSocketServerClosePreservesHealthyRotationAndTransportRetry(bool healthy, bool abort)
        {
            using var tc = new TestHostContext(this);
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            var server = new BrokerServer();
            server.Initialize(tc);
            SetField(server, "_brokerHttpClient", client);
            SetField(server, "_hasConnection", true);
            var sessionId = (await server.CreateSessionAsync(new TaskAgentSession { UseWebsocket = true }, CancellationToken.None)).SessionId;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var receive = ReceiveAsync(server, sessionId);
            var socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            await receive;
            if (healthy)
            {
                var lifetime = (Stopwatch)GetField(server, "_messageSocketLifetime");
                typeof(Stopwatch).GetField("_elapsed", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(lifetime, (long)(TimeSpan.FromSeconds(60).TotalSeconds * Stopwatch.Frequency));
            }

            if (abort)
            {
                socket.Abort();
            }
            else
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "rotate", timeout.Token);
            }
            receive = server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, useWebSocket: true, cancellationToken: timeout.Token);
            if (healthy)
            {
                Assert.Null(await receive);
            }
            else
            {
                await Assert.ThrowsAsync<WebSocketException>(() => receive);
            }
            Assert.Equal(healthy ? 0 : 1, GetField(server, "_webSocketFailures"));
            Assert.Single(handler.LastMessageIds);
            receive = server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Busy, "2.0.0", "linux", "x64", false, 1,
                useWebSocket: true, cancellationToken: timeout.Token);

            socket = await handler.NextSocketAsync();
            await SendAsync(socket, 2, "RunnerJobRequest");
            Assert.Equal(2, (await receive).MessageId);
            Assert.Equal(healthy ? 0 : 1, GetField(server, "_webSocketFailures"));
            Assert.Equal(2, handler.LastMessageIds.Count);
            Assert.Equal("1", handler.LastMessageIds[1]);
            Assert.Equal("Busy", handler.Statuses[1]);
        }

        [Theory]
        [InlineData(128)]
        [InlineData(1024 * 1024)]
        public async Task WebSocketReaderAssemblesFragmentsAndResetsPayloadBetweenMessages(int payloadSize)
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sessionId = Guid.NewGuid();
            var receive = NextAsync();
            var socket = await handler.NextSocketAsync();
            var json = JsonUtility.ToString(new TaskAgentMessage { MessageId = 1, MessageType = "RunnerJobRequest", Body = "first" });
            var payload = Encoding.UTF8.GetBytes(json.PadRight(payloadSize));
            var split = payload.Length / 2;
            await socket.SendAsync(new ArraySegment<byte>(payload, 0, split), WebSocketMessageType.Text, false, timeout.Token);
            await handler.AssertPingReplyAsync("partial-message", timeout.Token);
            Assert.False(receive.IsCompleted);
            await socket.SendAsync(new ArraySegment<byte>(payload, split, payload.Length - split), WebSocketMessageType.Text, true, timeout.Token);
            var message = await receive.WaitAsync(timeout.Token);
            Assert.Equal(1, message.MessageId);
            Assert.Equal("first", message.Body);

            await SendAsync(socket, 2, "JobCancellation");
            message = await NextAsync();
            Assert.Equal(2, message.MessageId);
            Assert.Equal("JobCancellation", message.MessageType);
            Assert.Equal("", message.Body);

            await socket.SendAsync(Encoding.UTF8.GetBytes("nu"), WebSocketMessageType.Text, false, timeout.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes("ll"), WebSocketMessageType.Text, true, timeout.Token);
            await Assert.ThrowsAsync<InvalidDataException>(NextAsync);
            var close = await socket.ReceiveAsync(new byte[256], timeout.Token);
            Assert.Equal(WebSocketCloseStatus.InvalidPayloadData, close.CloseStatus);
            Assert.Single(handler.LastMessageIds);
            Assert.Empty(handler.Acknowledged);

            Task<TaskAgentMessage> NextAsync() => client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0",
                TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
        }

        [Theory]
        [InlineData("binary")]
        [InlineData("oversized")]
        [InlineData("oversizedFragments")]
        [InlineData("protocolClose")]
        public async Task WebSocketEndpointDisposesProtocolFailuresBeforeNextCall(string failure)
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sessionId = Guid.NewGuid();
            var receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
            var socket = await handler.NextSocketAsync();
            if (failure == "protocolClose")
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.ProtocolError, "bad protocol", timeout.Token);
            }
            else if (failure == "oversizedFragments")
            {
                var fragment = new byte[512 * 1024];
                await socket.SendAsync(fragment, WebSocketMessageType.Text, false, timeout.Token);
                await socket.SendAsync(fragment, WebSocketMessageType.Text, false, timeout.Token);
                await handler.AssertPingReplyAsync("at-size-limit", timeout.Token);
                Assert.False(receive.IsCompleted);
                await socket.SendAsync(new byte[1], WebSocketMessageType.Text, true, timeout.Token);
            }
            else
            {
                var payload = failure == "oversized" ? new byte[1024 * 1024 + 1] : new byte[1];
                await socket.SendAsync(payload, failure == "binary" ? WebSocketMessageType.Binary : WebSocketMessageType.Text, true, timeout.Token);
            }

            await Assert.ThrowsAsync<InvalidDataException>(() => receive.WaitAsync(timeout.Token));
            receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
            socket = await handler.NextSocketAsync();
            await SendAsync(socket, 2, "RunnerJobRequest");
            Assert.Equal(2, (await receive).MessageId);
            Assert.Equal(2, handler.LastMessageIds.Count);
        }

        [Theory]
        [InlineData(WebSocketCloseStatus.NormalClosure, null)]
        [InlineData(WebSocketCloseStatus.EndpointUnavailable, null)]
        [InlineData(WebSocketCloseStatus.ProtocolError, typeof(InvalidDataException))]
        [InlineData(WebSocketCloseStatus.PolicyViolation, typeof(InvalidDataException))]
        [InlineData(WebSocketCloseStatus.InternalServerError, typeof(WebSocketException))]
        [InlineData((WebSocketCloseStatus)4404, typeof(WebSocketException))]
        public async Task WebSocketServerCloseIsAcknowledgedAndClassified(WebSocketCloseStatus status, Type expectedException)
        {
            var handler = new WebSocketHandler();
            using var client = new BrokerHttpClient(new Uri("http://broker.example/"), handler, disposeHandler: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sessionId = Guid.NewGuid();
            var receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
            var socket = await handler.NextSocketAsync();
            await socket.CloseOutputAsync(status, "closing", timeout.Token);

            var close = await socket.ReceiveAsync(new byte[256], timeout.Token);
            Assert.Equal(WebSocketMessageType.Close, close.MessageType);
            Assert.Equal(status, close.CloseStatus);
            if (expectedException == null)
            {
                Assert.Null(await receive.WaitAsync(timeout.Token));
            }
            else
            {
                await Assert.ThrowsAsync(expectedException, () => receive.WaitAsync(timeout.Token));
            }

            receive = client.GetRunnerMessageViaWebSocketAsync(sessionId, "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token);
            socket = await handler.NextSocketAsync();
            await SendAsync(socket, 1, "RunnerJobRequest");
            Assert.Equal(1, (await receive).MessageId);
            Assert.Equal(2, handler.LastMessageIds.Count);
        }

        private static Task<TaskAgentMessage> ReceiveAsync(BrokerServer server, Guid sessionId, long? lastMessageId = null)
        {
            return server.GetRunnerMessageAsync(sessionId, TaskAgentStatus.Online, "2.0.0", "linux", "x64", false, lastMessageId, true, CancellationToken.None);
        }

        private static Task SendAsync(WebSocket socket, long messageId, string messageType)
        {
            var json = JsonUtility.ToString(new TaskAgentMessage { MessageId = messageId, MessageType = messageType, Body = "" });
            return socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
        }

        private static object GetField(BrokerServer server, string name)
        {
            return typeof(BrokerServer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
        }

        private static void SetField(BrokerServer server, string name, object value)
        {
            typeof(BrokerServer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(server, value);
        }

        // Completes websocket upgrades over a loopback TCP pair so the real ClientWebSocket and BrokerHttpClient paths run.
        private sealed class WebSocketHandler : HttpMessageHandler
        {
            private readonly Channel<WebSocket> _sockets = Channel.CreateUnbounded<WebSocket>();
            private readonly List<IDisposable> _resources = new();

            public List<string> LastMessageIds { get; } = new();
            public List<string> Statuses { get; } = new();
            private Stream _serverStream;
            public ConcurrentQueue<long> Acknowledged { get; } = new();
            public ConcurrentQueue<Guid> AcknowledgedSessions { get; } = new();
            public bool FailAcknowledgements { get; set; }
            public bool ReturnUseWebsocket { get; set; } = true;

            public async Task<WebSocket> NextSocketAsync()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                return await _sockets.Reader.ReadAsync(timeout.Token);
            }

            public async Task AssertPingReplyAsync(string tag, CancellationToken cancellationToken)
            {
                var payload = Encoding.ASCII.GetBytes(tag);
                var frame = new byte[payload.Length + 2];
                frame[0] = 0x89;
                frame[1] = (byte)payload.Length;
                payload.CopyTo(frame, 2);
                await _serverStream.WriteAsync(frame, cancellationToken);
                var header = new byte[2];
                await _serverStream.ReadExactlyAsync(header, cancellationToken);
                Assert.Equal(0x8A, header[0]);
                Assert.Equal(0x80 | payload.Length, header[1]);
                var mask = new byte[4];
                await _serverStream.ReadExactlyAsync(mask, cancellationToken);
                var reply = new byte[payload.Length];
                await _serverStream.ReadExactlyAsync(reply, cancellationToken);
                for (int i = 0; i < reply.Length; i++)
                {
                    reply[i] ^= mask[i % mask.Length];
                }

                Assert.Equal(payload, reply);
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri.AbsolutePath;
                if (path == "/session" && request.Method == HttpMethod.Post)
                {
                    var session = new TaskAgentSession { SessionId = Guid.NewGuid(), UseWebsocket = ReturnUseWebsocket };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = request,
                        Content = new StringContent(JsonUtility.ToString(session), Encoding.UTF8, "application/json"),
                    };
                }

                if (path == "/session" && request.Method == HttpMethod.Delete)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
                }

                if (path.StartsWith("/message/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
                {
                    if (FailAcknowledgements)
                    {
                        return new HttpResponseMessage(HttpStatusCode.InternalServerError) { RequestMessage = request };
                    }

                    Acknowledged.Enqueue(long.Parse(path.Substring("/message/".Length)));
                    AcknowledgedSessions.Enqueue(Guid.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["sessionId"]));
                    return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
                }

                Assert.Equal("/message/websocket", path);
                var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                LastMessageIds.Add(query["lastMessageId"]);
                Statuses.Add(query["status"]);

                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                var clientTcp = new TcpClient();
                await clientTcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, cancellationToken);
                var serverTcp = await listener.AcceptTcpClientAsync(cancellationToken);
                _serverStream = serverTcp.GetStream();
                _resources.Add(clientTcp);
                _resources.Add(serverTcp);
                var serverSocket = WebSocket.CreateFromStream(serverTcp.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: Timeout.InfiniteTimeSpan);
                _resources.Add(serverSocket);
                _sockets.Writer.TryWrite(serverSocket);

                var key = request.Headers.GetValues("Sec-WebSocket-Key").Single();
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                var response = new HttpResponseMessage(HttpStatusCode.SwitchingProtocols)
                {
                    RequestMessage = request,
                    Content = new DuplexContent(clientTcp.GetStream()),
                };
                response.Headers.Connection.Add("Upgrade");
                response.Headers.Upgrade.Add(new System.Net.Http.Headers.ProductHeaderValue("websocket"));
                response.Headers.Add("Sec-WebSocket-Accept", accept);
                return response;
            }

            protected override void Dispose(bool disposing)
            {
                foreach (var resource in _resources)
                {
                    resource.Dispose();
                }

                base.Dispose(disposing);
            }
        }

        private sealed class DuplexContent : HttpContent
        {
            private readonly Stream _stream;

            public DuplexContent(Stream stream)
            {
                _stream = stream;
            }

            protected override Stream CreateContentReadStream(CancellationToken cancellationToken) => _stream;
            protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(_stream);
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) => throw new NotSupportedException();
            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }

        private sealed class FallbackHandler : HttpMessageHandler
        {
            public int WebSocketAttempts { get; private set; }
            public int LegacyPolls { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri.AbsolutePath == "/session" && request.Method == HttpMethod.Post)
                {
                    var session = new TaskAgentSession { SessionId = Guid.NewGuid(), UseWebsocket = false };
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = request,
                        Content = new StringContent(JsonUtility.ToString(session), Encoding.UTF8, "application/json"),
                    });
                }

                if (request.RequestUri.AbsolutePath == "/message/websocket")
                {
                    WebSocketAttempts++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
                }

                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/message", request.RequestUri.AbsolutePath);
                Assert.DoesNotContain("lastMessageId", request.RequestUri.Query);
                LegacyPolls++;
                var message = new TaskAgentMessage { MessageId = 42, MessageType = "RunnerJobRequest", Body = "job" };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(JsonUtility.ToString(message), Encoding.UTF8, "application/json"),
                });
            }
        }
    }
}
