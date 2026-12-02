using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using GitHub.DistributedTask.WebApi;
using GitHub.Runner.Listener;
using GitHub.Runner.Listener.Configuration;
using GitHub.Services.Common;
using GitHub.Services.WebApi;
using Moq;
using Xunit;

namespace GitHub.Runner.Common.Tests.Listener
{
    public sealed class BrokerMessageListenerL0
    {
        private readonly RunnerSettings _settings;
        private readonly Mock<IConfigurationManager> _config;
        private readonly Mock<IBrokerServer> _brokerServer;
        private readonly Mock<IRunnerServer> _runnerServer;
        private readonly Mock<ICredentialManager> _credMgr;

        public BrokerMessageListenerL0()
        {
            _settings = new RunnerSettings { AgentId = 1, AgentName = "myagent", PoolId = 123, PoolName = "default", ServerUrl = "http://myserver", WorkFolder = "_work", ServerUrlV2 = "http://myserverv2" };
            _config = new Mock<IConfigurationManager>();
            _config.Setup(x => x.LoadSettings()).Returns(_settings);
            _credMgr = new Mock<ICredentialManager>();
            _brokerServer = new Mock<IBrokerServer>();
            _runnerServer = new Mock<IRunnerServer>();
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task CreatesSession()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                var expectedSession = JsonUtility.FromString<TaskAgentSession>($"{{\"sessionId\":\"{Guid.NewGuid()}\"}}");
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null && y.BrokerSession),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);

                // Assert.
                Assert.Equal(CreateSessionResult.Success, result);
                _brokerServer
                   .Verify(x => x.CreateSessionAsync(
                       It.Is<TaskAgentSession>(y => y != null && y.BrokerSession),
                       tokenSource.Token), Times.Once());

                await listener.DeleteSessionAsync();
                _brokerServer.Verify(x => x.DeleteSessionAsync(expectedSession.SessionId, It.IsAny<CancellationToken>()), Times.Once());
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task HandleAuthMigrationChanged()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);

                // Assert.
                Assert.Equal(CreateSessionResult.Success, result);
                _brokerServer
                   .Verify(x => x.CreateSessionAsync(
                       It.Is<TaskAgentSession>(y => y != null),
                       tokenSource.Token), Times.Once());

                tc.EnableAuthMigration("L0Test");

                var traceFile = Path.GetTempFileName();
                File.Copy(tc.TraceFileName, traceFile, true);
                Assert.Contains("Auth migration changed", File.ReadAllText(traceFile));
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task CreatesSession_DeferAuthMigration()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                var throwException = true;
                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(async (TaskAgentSession session, CancellationToken token) =>
                    {
                        await Task.Yield();
                        if (throwException)
                        {
                            throwException = false;
                            throw new NotSupportedException("Error during create session");
                        }

                        return expectedSession;
                    });

                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                tc.EnableAuthMigration("L0Test");
                Assert.True(tc.AllowAuthMigration);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);

                // Assert.
                Assert.Equal(CreateSessionResult.Success, result);
                _brokerServer
                   .Verify(x => x.CreateSessionAsync(
                       It.Is<TaskAgentSession>(y => y != null),
                       tokenSource.Token), Times.Exactly(2));
                _credMgr.Verify(x => x.LoadCredentials(true), Times.Exactly(2));

                Assert.False(tc.AllowAuthMigration);
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task GetNextMessage()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                var expectedMessage = new TaskAgentMessage();
                _brokerServer
                    .Setup(x => x.GetRunnerMessageAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<TaskAgentStatus>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<bool>(),
                        It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Returns(Task.FromResult(expectedMessage));

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);
                Assert.Equal(CreateSessionResult.Success, result);

                TaskAgentMessage message = await listener.GetNextMessageAsync(tokenSource.Token);
                trace.Info("message: {0}", message);

                // Assert.
                Assert.Equal(expectedMessage, message);
                _brokerServer
                   .Verify(x => x.GetRunnerMessageAsync(
                       It.IsAny<Guid>(),
                       It.IsAny<TaskAgentStatus>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<bool>(),
                       It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once());

                _brokerServer.Verify(x => x.ConnectAsync(It.IsAny<Uri>(), It.IsAny<VssCredentials>()), Times.Once());

                _credMgr.Verify(x => x.LoadCredentials(true), Times.Once());
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WebSocketTransportFailuresRefreshAndBackOffWithReceiptCursor(bool cancelDuringBackoff)
        {
            using var tc = CreateTestContext();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var terminal = new Mock<ITerminal>();
            tc.SetSingleton<ITerminal>(terminal.Object);
            _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());
            var session = new TaskAgentSession { SessionId = Guid.NewGuid(), UseWebsocket = true };
            _brokerServer.Setup(x => x.CreateSessionAsync(It.IsAny<TaskAgentSession>(), timeout.Token)).ReturnsAsync(session);
            var calls = new List<string>();
            var delays = new List<TimeSpan>();
            var hints = new List<long?>();
            _brokerServer.Setup(x => x.ConnectAsync(It.IsAny<Uri>(), It.IsAny<VssCredentials>()))
                .Callback(() => calls.Add("refresh")).Returns(Task.CompletedTask);
            tc.Delaying += (_, args) =>
            {
                Assert.Equal(timeout.Token, args.Token);
                calls.Add("delay");
                delays.Add(args.Delay);
                if (cancelDuringBackoff)
                {
                    timeout.Cancel();
                    args.Token.ThrowIfCancellationRequested();
                }
            };
            var first = new TaskAgentMessage { MessageId = 42 };
            var next = new TaskAgentMessage { MessageId = 43 };
            var attempt = 0;
            _brokerServer.Setup(x => x.GetRunnerMessageAsync(session.SessionId, It.IsAny<TaskAgentStatus>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<long?>(), true, It.IsAny<CancellationToken>()))
                .Callback((Guid id, TaskAgentStatus status, string version, string os, string arch, bool disableUpdate, long? cursor, bool useWebSocket, CancellationToken token) => hints.Add(cursor))
                .Returns(() =>
                {
                    switch (attempt++)
                    {
                        case 0:
                            return Task.FromResult(first);
                        case <= 6:
                        case >= 8 and <= 13:
                            calls.Add("failure");
                            return Task.FromException<TaskAgentMessage>(new WebSocketException("Connection lost"));
                        case 7:
                        case 14:
                            calls.Add("empty");
                            return Task.FromResult<TaskAgentMessage>(null);
                        default:
                            calls.Add("message");
                            return Task.FromResult(next);
                    }
                });

            var listener = new BrokerMessageListener();
            listener.Initialize(tc);
            Assert.Equal(CreateSessionResult.Success, await listener.CreateSessionAsync(timeout.Token));
            calls.Clear();
            Assert.Same(first, await listener.GetNextMessageAsync(timeout.Token));
            if (cancelDuringBackoff)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listener.GetNextMessageAsync(timeout.Token));
            }
            else
            {
                Assert.Same(next, await listener.GetNextMessageAsync(timeout.Token));
            }

            Assert.Null(hints[0]);
            Assert.Equal(cancelDuringBackoff ? 2 : 16, hints.Count);
            Assert.All(hints.GetRange(1, hints.Count - 1), hint => Assert.Equal(42L, hint));
            var expectedCalls = new List<string>();
            var failureCount = cancelDuringBackoff ? 1 : 12;
            for (var i = 0; i < failureCount; i++)
            {
                expectedCalls.AddRange(new[] { "failure", "refresh", "delay" });
                Assert.InRange(delays[i], TimeSpan.FromSeconds(i % 6 < 5 ? 15 : 30), TimeSpan.FromSeconds(i % 6 < 5 ? 30 : 60));
                if (!cancelDuringBackoff && i % 6 == 5)
                {
                    expectedCalls.Add("empty");
                }
            }
            if (!cancelDuringBackoff)
            {
                expectedCalls.Add("message");
            }
            Assert.Equal(expectedCalls, calls);
            Assert.Equal(failureCount, delays.Count);
            terminal.Verify(x => x.WriteError(It.Is<string>(s => s.Contains("Runner connect error: Connection lost"))), Times.Exactly(cancelDuringBackoff ? 1 : 2));
            terminal.Verify(x => x.WriteLine(It.Is<string>(s => s.EndsWith(": Runner reconnected.")), null, false), Times.Exactly(cancelDuringBackoff ? 0 : 2));
            _brokerServer.Verify(x => x.CreateSessionAsync(It.IsAny<TaskAgentSession>(), It.IsAny<CancellationToken>()), Times.Once());
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task GetNextMessagePassesLastReceivedIdRegardlessOfDeleteForSession()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());
                var acknowledged = new TaskAgentMessage { MessageId = 5 };
                var skipped = new TaskAgentMessage { MessageId = 6 };
                var failed = new TaskAgentMessage { MessageId = 7 };
                var messages = new System.Collections.Generic.Queue<TaskAgentMessage>(new[]
                {
                    acknowledged, skipped, failed, null, new TaskAgentMessage { MessageId = 8 }, new TaskAgentMessage { MessageId = 9 },
                });
                var hints = new System.Collections.Generic.List<long?>();
                _brokerServer
                    .Setup(x => x.GetRunnerMessageAsync(
                        It.IsAny<Guid>(), It.IsAny<TaskAgentStatus>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Callback((Guid sessionId, TaskAgentStatus status, string version, string os, string architecture, bool disableUpdate, long? lastMessageId, bool useWebSocket, CancellationToken token) => hints.Add(lastMessageId))
                    .ReturnsAsync(() => messages.Dequeue());

                Guid sessionId = default;
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(It.IsAny<TaskAgentSession>(), tokenSource.Token))
                    .ReturnsAsync(() => new TaskAgentSession { SessionId = sessionId = Guid.NewGuid() });
                _brokerServer.Setup(x => x.DeleteRunnerMessageAsync(It.IsAny<Guid>(), acknowledged.MessageId)).Returns(Task.CompletedTask);
                _brokerServer.Setup(x => x.DeleteRunnerMessageAsync(It.IsAny<Guid>(), failed.MessageId)).ThrowsAsync(new InvalidOperationException());

                BrokerMessageListener listener = new();
                listener.Initialize(tc);
                Assert.Equal(CreateSessionResult.Success, await listener.CreateSessionAsync(tokenSource.Token));
                await listener.GetNextMessageAsync(tokenSource.Token);

                await listener.DeleteMessageAsync(acknowledged);
                _brokerServer.Verify(x => x.DeleteRunnerMessageAsync(sessionId, acknowledged.MessageId), Times.Once());
                await listener.GetNextMessageAsync(tokenSource.Token);
                await listener.GetNextMessageAsync(tokenSource.Token);
                await Assert.ThrowsAsync<InvalidOperationException>(() => listener.DeleteMessageAsync(failed));
                await listener.GetNextMessageAsync(tokenSource.Token);

                Assert.Equal(CreateSessionResult.Success, await listener.CreateSessionAsync(tokenSource.Token));
                await listener.GetNextMessageAsync(tokenSource.Token);

                Assert.Equal(new long?[] { null, 5, 6, 7, 7, null }, hints);
                _brokerServer.Verify(x => x.DeleteRunnerMessageAsync(It.IsAny<Guid>(), skipped.MessageId), Times.Never());
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task GetNextMessage_EnableAuthMigration()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                var expectedMessage = new TaskAgentMessage();
                _brokerServer
                    .Setup(x => x.GetRunnerMessageAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<TaskAgentStatus>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<bool>(),
                        It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Returns(Task.FromResult(expectedMessage));

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);
                Assert.Equal(CreateSessionResult.Success, result);

                tc.EnableAuthMigration("L0Test");

                TaskAgentMessage message = await listener.GetNextMessageAsync(tokenSource.Token);
                trace.Info("message: {0}", message);

                // Assert.
                Assert.Equal(expectedMessage, message);
                _brokerServer
                   .Verify(x => x.GetRunnerMessageAsync(
                       It.IsAny<Guid>(),
                       It.IsAny<TaskAgentStatus>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<bool>(),
                       It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once());

                _brokerServer.Verify(x => x.ConnectAsync(It.IsAny<Uri>(), It.IsAny<VssCredentials>()), Times.Exactly(2));

                _credMgr.Verify(x => x.LoadCredentials(true), Times.Exactly(2));

                Assert.True(tc.AllowAuthMigration);
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task GetNextMessage_AuthMigrationFallback()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                tc.EnableAuthMigration("L0Test");

                // Arrange.
                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                var expectedMessage = new TaskAgentMessage();
                _brokerServer
                    .Setup(x => x.GetRunnerMessageAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<TaskAgentStatus>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<bool>(),
                        It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Returns(async (Guid sessionId, TaskAgentStatus status, string version, string os, string architecture, bool disableUpdate, long? lastMessageId, bool useWebSocket, CancellationToken token) =>
                    {
                        await Task.Yield();
                        if (tc.AllowAuthMigration)
                        {
                            throw new NotSupportedException("Error during get message");
                        }

                        return expectedMessage;
                    });

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);
                Assert.Equal(CreateSessionResult.Success, result);

                Assert.True(tc.AllowAuthMigration);

                TaskAgentMessage message = await listener.GetNextMessageAsync(tokenSource.Token);
                trace.Info("message: {0}", message);

                // Assert.
                Assert.Equal(expectedMessage, message);
                _brokerServer
                   .Verify(x => x.GetRunnerMessageAsync(
                       It.IsAny<Guid>(),
                       It.IsAny<TaskAgentStatus>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<bool>(),
                       It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Exactly(2));

                _brokerServer.Verify(x => x.ConnectAsync(It.IsAny<Uri>(), It.IsAny<VssCredentials>()), Times.Exactly(3));

                _credMgr.Verify(x => x.LoadCredentials(true), Times.Exactly(3));

                Assert.False(tc.AllowAuthMigration);
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task GetNextMessage_RecreatesSessionOnSessionExpired()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                var expectedMessage = new TaskAgentMessage();
                var throwSessionExpired = true;
                _brokerServer
                    .Setup(x => x.GetRunnerMessageAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<TaskAgentStatus>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<bool>(),
                        It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Returns(async (Guid sessionId, TaskAgentStatus status, string version, string os, string architecture, bool disableUpdate, long? lastMessageId, bool useWebSocket, CancellationToken token) =>
                    {
                        await Task.Yield();
                        if (throwSessionExpired)
                        {
                            throwSessionExpired = false;
                            throw new TaskAgentSessionExpiredException("Runner session is invalid");
                        }

                        return expectedMessage;
                    });

                // Act.
                BrokerMessageListener listener = new();
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);
                Assert.Equal(CreateSessionResult.Success, result);

                TaskAgentMessage message = await listener.GetNextMessageAsync(tokenSource.Token);
                trace.Info("message: {0}", message);

                // Assert.
                Assert.Equal(expectedMessage, message);
                _brokerServer
                   .Verify(x => x.GetRunnerMessageAsync(
                       It.IsAny<Guid>(),
                       It.IsAny<TaskAgentStatus>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<string>(),
                       It.IsAny<bool>(),
                       It.IsAny<long?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Exactly(2));

                // Session recreated once on the expired exception (plus the initial create above).
                _brokerServer
                   .Verify(x => x.CreateSessionAsync(
                       It.Is<TaskAgentSession>(y => y != null),
                       tokenSource.Token), Times.Exactly(2));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task GetNextMessagePassesServerReturnedUseWebsocket(bool returned)
        {
            using var tc = CreateTestContext();
            _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());
            var session = new TaskAgentSession { SessionId = Guid.NewGuid(), UseWebsocket = returned };
            _brokerServer.Setup(x => x.CreateSessionAsync(It.Is<TaskAgentSession>(s => s.UseWebsocket), It.IsAny<CancellationToken>()))
                .ReturnsAsync(session);
            var message = new TaskAgentMessage { MessageId = 1 };
            _brokerServer.Setup(x => x.GetRunnerMessageAsync(session.SessionId, It.IsAny<TaskAgentStatus>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<long?>(), returned, It.IsAny<CancellationToken>()))
                .ReturnsAsync(message);

            var listener = new BrokerMessageListener();
            listener.Initialize(tc);
            Assert.Equal(CreateSessionResult.Success, await listener.CreateSessionAsync(CancellationToken.None));
            Assert.Same(message, await listener.GetNextMessageAsync(CancellationToken.None));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WebSocketOutageRecreatesSessionWithLegacyDelivery(bool skipSessionRecover)
        {
            using var tc = CreateTestContext();
            _settings.SkipSessionRecover = skipSessionRecover;
            _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());
            var session = new TaskAgentSession { SessionId = Guid.NewGuid(), UseWebsocket = true };
            var legacySession = new TaskAgentSession { SessionId = Guid.NewGuid() };
            var calls = new List<string>();
            _brokerServer.Setup(x => x.CreateSessionAsync(It.Is<TaskAgentSession>(s => s.UseWebsocket), It.IsAny<CancellationToken>()))
                .ReturnsAsync(session);
            _brokerServer.Setup(x => x.CreateSessionAsync(It.Is<TaskAgentSession>(s => !s.UseWebsocket), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("create-legacy"))
                .ReturnsAsync(legacySession);
            _brokerServer.Setup(x => x.DeleteSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback<Guid, CancellationToken>((id, _) => calls.Add($"delete-{id}"))
                .Returns(Task.CompletedTask);
            var firstMessage = new TaskAgentMessage { MessageId = 42 };
            var recoveredMessage = new TaskAgentMessage { MessageId = 43 };
            _brokerServer.SetupSequence(x => x.GetRunnerMessageAsync(session.SessionId, It.IsAny<TaskAgentStatus>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<long?>(), true, It.IsAny<CancellationToken>()))
                .ReturnsAsync(firstMessage)
                .ThrowsAsync(new MessageWebSocketUnavailableException("websocket outage", new IOException()));
            _brokerServer.Setup(x => x.GetRunnerMessageAsync(legacySession.SessionId, It.IsAny<TaskAgentStatus>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), null, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(recoveredMessage);

            var listener = new BrokerMessageListener();
            listener.Initialize(tc);
            Assert.Equal(CreateSessionResult.Success, await listener.CreateSessionAsync(CancellationToken.None));
            Assert.Same(firstMessage, await listener.GetNextMessageAsync(CancellationToken.None));
            Assert.Same(recoveredMessage, await listener.GetNextMessageAsync(CancellationToken.None));
            _brokerServer.Verify(x => x.CreateSessionAsync(It.Is<TaskAgentSession>(s => !s.UseWebsocket), It.IsAny<CancellationToken>()), Times.Once());
            _brokerServer.Verify(x => x.DeleteSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once());
            Assert.Equal(new[] { $"delete-{session.SessionId}", "create-legacy" }, calls.ToArray());

            // Later session creation must continue requesting legacy delivery.
            Assert.Equal(CreateSessionResult.Success, await listener.CreateSessionAsync(CancellationToken.None));
            _brokerServer.Verify(x => x.CreateSessionAsync(It.Is<TaskAgentSession>(s => !s.UseWebsocket), It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Runner")]
        public async Task CreatesSessionWithProvidedSettings()
        {
            using (TestHostContext tc = CreateTestContext())
            using (var tokenSource = new CancellationTokenSource())
            {
                Tracing trace = tc.GetTrace();

                // Arrange.
                var expectedSession = new TaskAgentSession();
                _brokerServer
                    .Setup(x => x.CreateSessionAsync(
                        It.Is<TaskAgentSession>(y => y != null),
                        tokenSource.Token))
                    .Returns(Task.FromResult(expectedSession));

                _credMgr.Setup(x => x.LoadCredentials(true)).Returns(new VssCredentials());

                // Make sure the config is never called when settings are provided
                _config.Setup(x => x.LoadSettings()).Throws(new InvalidOperationException("Should not be called"));

                // Act.
                // Use the constructor that accepts settings
                BrokerMessageListener listener = new(_settings);
                listener.Initialize(tc);

                CreateSessionResult result = await listener.CreateSessionAsync(tokenSource.Token);
                trace.Info("result: {0}", result);

                // Assert.
                Assert.Equal(CreateSessionResult.Success, result);
                _brokerServer
                   .Verify(x => x.CreateSessionAsync(
                       It.Is<TaskAgentSession>(y => y != null),
                       tokenSource.Token), Times.Once());

                // Verify LoadSettings was never called
                _config.Verify(x => x.LoadSettings(), Times.Never());
            }
        }

        private TestHostContext CreateTestContext([CallerMemberName] String testName = "")
        {
            TestHostContext tc = new(this, testName);
            tc.SetSingleton<IConfigurationManager>(_config.Object);
            tc.SetSingleton<ICredentialManager>(_credMgr.Object);
            tc.SetSingleton<IBrokerServer>(_brokerServer.Object);
            tc.SetSingleton<IRunnerServer>(_runnerServer.Object);
            return tc;
        }
    }
}
