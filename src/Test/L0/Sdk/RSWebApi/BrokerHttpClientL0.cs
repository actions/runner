using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GitHub.DistributedTask.WebApi;
using GitHub.Runner.Sdk;
using GitHub.Services.Common;
using GitHub.Services.WebApi;
using Newtonsoft.Json.Linq;
using Xunit;

namespace GitHub.Actions.RunService.WebApi.Tests;

public sealed class BrokerHttpClientL0
{
    [Theory]
    [InlineData(403, BrokerErrorKind.RunnerVersionTooOld, typeof(AccessDeniedException))]
    [InlineData(404, BrokerErrorKind.RunnerNotFound, typeof(RunnerNotFoundException))]
    [InlineData(404, BrokerErrorKind.HostedRunnerDeprovisioned, typeof(HostedRunnerDeprovisionedException))]
    [InlineData(400, BrokerErrorKind.RunnerSessionInvalid, typeof(TaskAgentSessionExpiredException))]
    public async Task RejectedWebSocketHandshakeMapsErrorKindHeaderLikePoll(int status, string errorKind, Type exceptionType)
    {
        var error = new BrokerError
        {
            Source = "actions-broker-listener",
            ErrorKind = errorKind,
            StatusCode = status,
            Message = "Listener rejected this runner",
        };
        var socketError = await RejectWebSocketAsync(status, JsonUtility.ToString(error), $"X-Broker-Error-Kind: {errorKind}");
        using var pollClient = CreateClient((HttpStatusCode)status, error);
        var pollError = await Record.ExceptionAsync(() =>
            pollClient.GetRunnerMessageAsync(Guid.NewGuid(), "2.0.0", TaskAgentStatus.Online));

        Assert.IsType(exceptionType, socketError);
        Assert.IsType(exceptionType, pollError);
        Assert.Contains($"status {status}", socketError.Message);
        if (socketError is AccessDeniedException denied)
        {
            Assert.Equal(1, denied.ErrorCode);
        }
    }

    [Theory]
    // An older listener sends only the typed body; the websocket handshake cannot read it.
    [InlineData(404, "{\"source\":\"actions-broker-listener\",\"errorKind\":\"RunnerNotFound\"}", null)]
    [InlineData(400, "", null)]
    [InlineData(409, "", null)]
    [InlineData(503, "", null)]
    [InlineData(404, "<html>proxy not found</html>", null)]
    [InlineData(404, "", "X-Broker-Error-Kind: UnknownError")]
    [InlineData(404, "", "X-Broker-Error-Kind: ")]
    [InlineData(404, "", "X-Broker-Error: RunnerNotFound")]
    public async Task RejectedWebSocketHandshakeWithoutKnownErrorKindStaysTransient(int status, string body, string header)
    {
        Assert.IsType<WebSocketException>(await RejectWebSocketAsync(status, body, header));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task RejectedWebSocketHandshakeUsesRecognizedErrorKindBeforeStatus(int status)
    {
        Assert.IsType<TaskAgentSessionExpiredException>(await RejectWebSocketAsync(
            status, "", $"X-Broker-Error-Kind: {BrokerErrorKind.RunnerSessionInvalid}"));
    }

    [Theory]
    [InlineData(401, null, typeof(VssUnauthorizedException))]
    [InlineData(401, "X-Broker-Error-Kind: UnknownError", typeof(VssUnauthorizedException))]
    [InlineData(401, "X-Broker-Error-Kind: ", typeof(VssUnauthorizedException))]
    [InlineData(403, null, typeof(AccessDeniedException))]
    [InlineData(403, "X-Broker-Error-Kind: UnknownError", typeof(AccessDeniedException))]
    [InlineData(403, "X-Broker-Error-Kind: ", typeof(AccessDeniedException))]
    public async Task RejectedWebSocketHandshakeFallsBackToStatusWithoutKnownErrorKind(int status, string header, Type exceptionType)
    {
        var error = await RejectWebSocketAsync(status, "", header);
        Assert.IsType(exceptionType, error);
        if (error is AccessDeniedException denied)
        {
            Assert.NotEqual(1, denied.ErrorCode);
        }
    }

    [Fact]
    public async Task WebSocketHandshakePreservesPipelineUnauthorizedException()
    {
        var unauthorized = new VssUnauthorizedException("Expired credentials");
        using var client = new BrokerHttpClient(
            new Uri("https://broker.actions.githubusercontent.com/"),
            new StaticResponseHandler(null, _ => throw unauthorized),
            disposeHandler: true);

        var error = await Record.ExceptionAsync(() =>
            client.GetRunnerMessageViaWebSocketAsync(Guid.NewGuid(), "2.0.0", TaskAgentStatus.Online, "linux", "x64", false));

        Assert.Same(unauthorized, error);
    }

    [Fact]
    public async Task WebSocketHandshakeHonorsCancellationBeforeResponse()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new BrokerHttpClient(
            new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/"),
            new HttpClientHandler { UseProxy = false },
            disposeHandler: true);

        var connect = client.GetRunnerMessageViaWebSocketAsync(Guid.NewGuid(), "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: cancellation.Token);
        using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string line;
        do
        {
            line = await reader.ReadLineAsync(timeout.Token);
            Assert.NotNull(line);
        }
        while (line.Length != 0);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.WaitAsync(timeout.Token));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(99999999999999L)]
    public async Task QueueAcknowledgementUsesNumericMessageId(long messageId)
    {
        var sessionId = Guid.NewGuid();
        using var client = new BrokerHttpClient(
            new Uri("https://broker.actions.githubusercontent.com/"),
            new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.NoContent), request =>
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.Equal($"/message/{messageId}?sessionId={sessionId}", request.RequestUri.PathAndQuery);
                Assert.Null(request.Content);
            }),
            disposeHandler: true);

        await client.AcknowledgeQueueMessageAsync(messageId, sessionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionSerializationIncludesBrokerSessionOnlyWhenTrue(bool brokerSession)
    {
        var session = new TaskAgentSession { BrokerSession = brokerSession };
        using var content = new ObjectContent<TaskAgentSession>(session, new VssJsonMediaTypeFormatter(true));
        var payload = JObject.Parse(await content.ReadAsStringAsync());

        if (brokerSession)
        {
            Assert.Equal(JTokenType.Boolean, payload["brokerSession"].Type);
            Assert.True(payload.Value<bool>("brokerSession"));
        }
        else
        {
            Assert.Null(payload["brokerSession"]);
        }
    }

    [Fact]
    public async Task DeleteSessionAsyncIncludesOwnedSessionId()
    {
        var sessionId = Guid.NewGuid();
        Uri requestUri = null;
        using var client = new BrokerHttpClient(
            new Uri("https://broker.actions.githubusercontent.com/"),
            new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.NoContent), request =>
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                requestUri = request.RequestUri;
            }),
            disposeHandler: true);

        await client.DeleteSessionAsync(sessionId);

        Assert.Equal($"/session?sessionId={sessionId}", requestUri.PathAndQuery);
    }

    [Fact]
    public async Task AcknowledgeRunnerRequestAsyncThrowsRunnerRequestJobNotFoundException()
    {
        using var client = CreateClient(
            HttpStatusCode.NotFound,
            new BrokerError
            {
                Source = "actions-broker-listener",
                ErrorKind = BrokerErrorKind.AcknowledgeJobNotFound,
                StatusCode = (int)HttpStatusCode.NotFound,
                Message = "Assigned job no longer exists",
            });

        await Assert.ThrowsAsync<RunnerRequestJobNotFoundException>(() =>
            client.AcknowledgeRunnerRequestAsync("runner-request", Guid.NewGuid(), "2.0.0", TaskAgentStatus.Online, cancellationToken: CancellationToken.None));
    }

    [Fact]
    public async Task AcknowledgeRunnerRequestAsyncKeepsRunnerNotFoundClassification()
    {
        using var client = CreateClient(
            HttpStatusCode.NotFound,
            new BrokerError
            {
                Source = "actions-broker-listener",
                ErrorKind = BrokerErrorKind.RunnerNotFound,
                StatusCode = (int)HttpStatusCode.NotFound,
                Message = "Runner not found",
            });

        await Assert.ThrowsAsync<RunnerNotFoundException>(() =>
            client.AcknowledgeRunnerRequestAsync("runner-request", Guid.NewGuid(), "2.0.0", TaskAgentStatus.Online, cancellationToken: CancellationToken.None));
    }

    private static async Task<Exception> RejectWebSocketAsync(int status, string body, string headerLine = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var uri = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        var server = RespondAsync();
        using var client = new BrokerHttpClient(uri, new HttpClientHandler { UseProxy = false }, disposeHandler: true);
        var error = await Record.ExceptionAsync(() =>
            client.GetRunnerMessageViaWebSocketAsync(Guid.NewGuid(), "2.0.0", TaskAgentStatus.Online, "linux", "x64", false, cancellationToken: timeout.Token));
        await server;
        return error;

        async Task RespondAsync()
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.StartsWith("GET /message/websocket?", await reader.ReadLineAsync(timeout.Token));
            string line;
            do
            {
                line = await reader.ReadLineAsync(timeout.Token);
                Assert.NotNull(line);
            }
            while (line.Length != 0);

            var payload = Encoding.UTF8.GetBytes(body);
            var errorHeader = headerLine == null ? "" : $"{headerLine}\r\n";
            var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Rejected\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\n{errorHeader}Connection: close\r\n\r\n");
            await stream.WriteAsync(headers, timeout.Token);
            await stream.WriteAsync(payload, timeout.Token);
        }
    }

    private static BrokerHttpClient CreateClient(HttpStatusCode statusCode, BrokerError brokerError)
    {
        return new BrokerHttpClient(
            new Uri("https://broker.actions.githubusercontent.com/"),
            new StaticResponseHandler(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(JsonUtility.ToString(brokerError), Encoding.UTF8, "application/json"),
            }),
            disposeHandler: true);
    }

    private sealed class StaticResponseHandler : HttpMessageHandler
    {
        private readonly HttpResponseMessage _response;
        private readonly Action<HttpRequestMessage> _inspectRequest;

        public StaticResponseHandler(HttpResponseMessage response, Action<HttpRequestMessage> inspectRequest = null)
        {
            _response = response;
            _inspectRequest = inspectRequest;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _inspectRequest?.Invoke(request);
            _response.RequestMessage = request;
            return Task.FromResult(_response);
        }
    }
}
