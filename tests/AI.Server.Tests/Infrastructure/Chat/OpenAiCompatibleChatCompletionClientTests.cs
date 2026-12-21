namespace AI.Infrastructure.Tests.Chat;

using AI.Application.Chat;
using AI.Application.Resources;
using AI.Infrastructure.Chat;
using Moq;
using Moq.Protected;
using Shouldly;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using Xunit;

public class OpenAiCompatibleChatCompletionClientTests
{
    private readonly Mock<HttpMessageHandler> _handler = new(MockBehavior.Strict);

    [Fact]
    public async Task ShouldSendStoredImageAsMultimodalContent()
    {
        var projectId = Guid.NewGuid();
        var assetId = new string('a', 64);
        var images = new Mock<IResourceAssetService>();
        images.Setup(item => item.ReadAsync(projectId, assetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResourceAsset([1, 2, 3], "image/png"));
        var client = CreateInstance(images: images.Object);
        string? payload = null;
        _handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                payload = request.Content!.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult())
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, """{"choices":[{"message":{"content":"A picture"}}]}"""));

        await client.CompleteAsync(new ChatCompletionRequest("https://llm.example/v1", "model", null, string.Empty,
            ContextMessages: [new ChatCompletionMessage("user", string.Empty, ImageAssetIds: [assetId])],
            ProjectId: projectId), CancellationToken.None);

        using var document = JsonDocument.Parse(payload.ShouldNotBeNull());
        var parts = document.RootElement.GetProperty("messages")[0].GetProperty("content");
        parts[0].GetProperty("type").GetString().ShouldBe("text");
        parts[1].GetProperty("type").GetString().ShouldBe("image_url");
        parts[1].GetProperty("image_url").GetProperty("url").GetString().ShouldBe("data:image/png;base64,AQID");
    }

    [Fact]
    public async Task ShouldSendOpenAiCompatibleRequestWithBearerToken()
    {
        // Given
        var client = CreateInstance();
        HttpRequestMessage? capturedRequest = null;
        string? capturedContent = null;
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
            {
                capturedRequest = request;
                capturedContent = request.Content!.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult();
            })
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, """{"model":"test-model","choices":[{"message":{"content":"Hello"}}]}"""));

        // When
        var response = await client.CompleteAsync(
            new ChatCompletionRequest("https://llm.example/v1", "test-model", "secret", "Hi"),
            CancellationToken.None);

        // Then
        response.ShouldBe(new ChatCompletionResponse("Hello", "test-model"));
        capturedRequest.ShouldNotBeNull();
        capturedRequest.RequestUri.ShouldBe(new Uri("https://llm.example/v1/chat/completions"));
        capturedRequest.Headers.Authorization?.Scheme.ShouldBe("Bearer");
        capturedRequest.Headers.Authorization?.Parameter.ShouldBe("secret");
        capturedContent.ShouldNotBeNull();
        capturedContent.ShouldContain("\"model\":\"test-model\"");
        capturedContent.ShouldContain("\"stream\":false");
        capturedContent.ShouldNotContain("reasoning_effort");
    }

    [Fact]
    public async Task ShouldSendConfiguredReasoningEffort()
    {
        var client = CreateInstance();
        string? payload = null;
        _handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                payload = request.Content!.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult())
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Hello"}}]}"""));

        await client.CompleteAsync(new ChatCompletionRequest("https://llm.example/v1", "model", null, "Hi",
            ReasoningEffort: "low"), CancellationToken.None);

        using var document = JsonDocument.Parse(payload.ShouldNotBeNull());
        document.RootElement.GetProperty("reasoning_effort").GetString().ShouldBe("low");
    }

    [Fact]
    public async Task ShouldNotSendAuthorizationWhenApiKeyIsEmpty()
    {
        // Given
        var client = CreateInstance();
        HttpRequestMessage? capturedRequest = null;
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) => capturedRequest = request)
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Hello"}}]}"""));

        // When
        await client.CompleteAsync(
            new ChatCompletionRequest("http://llm.example/v1", "test-model", " ", "Hi"),
            CancellationToken.None);

        // Then
        capturedRequest.ShouldNotBeNull();
        capturedRequest.Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task ShouldSendSelectedBranchAsCompletionContext()
    {
        // Given
        var client = CreateInstance();
        string? capturedContent = null;
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                capturedContent = request.Content!.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult())
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Hello"}}]}"""));

        // When
        await client.CompleteAsync(new ChatCompletionRequest(
            "https://llm.example/v1",
            "test-model",
            null,
            "New question",
            ContextMessages: [
                new ChatCompletionMessage("user", "First question"),
                new ChatCompletionMessage("assistant", "First answer"),
                new ChatCompletionMessage("user", "New question")]), CancellationToken.None);

        // Then
        capturedContent.ShouldNotBeNull();
        capturedContent.ShouldContain("First question");
        capturedContent.ShouldContain("First answer");
        capturedContent.ShouldContain("New question");
    }

    [Fact]
    public async Task ShouldRequestAndReadStreamingChunks()
    {
        string? capturedContent = null;
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                capturedContent = request.Content!.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult())
            .ReturnsAsync(CreateResponse(
                HttpStatusCode.OK,
                "data: {\"model\":\"test-model\",\"choices\":[{\"delta\":{\"content\":\"Hello\"}}]}\n\ndata: [DONE]\n\n"));
        var chunks = new List<string>();

        await foreach (var chunk in CreateInstance().StreamAsync(
                           new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
                           CancellationToken.None))
        {
            chunks.Add(chunk.Content);
        }

        chunks.ShouldBe(["Hello"]);
        capturedContent.ShouldNotBeNull();
        capturedContent.ShouldContain("\"stream\":true");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task ShouldKeepAStreamAliveWhileTheModelReasonsBeforeItsFirstText()
    {
        var pipe = new System.IO.Pipelines.Pipe();
        var writing = Task.Run(async () =>
        {
            try
            {
                for (var step = 0; step < 20; step++)
                {
                    await Task.Delay(30, TestContext.Current.CancellationToken);
                    await Write(pipe, """data: {"choices":[{"delta":{"reasoning_content":"..."}}]}""");
                }
                await Write(pipe, """data: {"choices":[{"delta":{"content":"Hello"}}]}""");
                await Write(pipe, """data: {"choices":[{"delta":{},"finish_reason":"stop"}]}""");
                await Write(pipe, "data: [DONE]");
            }
            finally
            {
                await pipe.Writer.CompleteAsync();
            }
        }, TestContext.Current.CancellationToken);
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(pipe.Reader.AsStream())
            });
        var chunks = new List<string>();

        await foreach (var chunk in CreateInstance(policy: new ChatTransportPolicy(
                               firstTokenTimeout: TimeSpan.FromMilliseconds(200),
                               streamIdleTimeout: TimeSpan.FromSeconds(5))).StreamAsync(
                               new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
                               TestContext.Current.CancellationToken))
        {
            chunks.Add(chunk.Content);
        }
        await writing;

        chunks.ShouldBe(["Hello", ""]);
    }

    [Fact]
    public async Task ShouldIncludeResponseBodyInErrorMessage()
    {
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(CreateResponse(
                HttpStatusCode.BadRequest,
                """{"error":{"message":"This model's maximum context length is 32768 tokens."}}"""));

        var error = await Should.ThrowAsync<HttpRequestException>(() => CreateInstance().CompleteAsync(
            new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
            CancellationToken.None));

        error.Message.ShouldContain("400");
        error.Message.ShouldContain("maximum context length is 32768 tokens");
    }

    [Fact]
    public async Task ShouldTruncateAnOverlongErrorBody()
    {
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(CreateResponse(HttpStatusCode.BadRequest, new string('x', 5000)));

        var error = await Should.ThrowAsync<HttpRequestException>(() => CreateInstance().CompleteAsync(
            new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
            CancellationToken.None));

        error.Message.Length.ShouldBeLessThan(2100);
        error.Message.ShouldEndWith("…");
    }

    [Fact]
    public async Task ShouldIncludeResponseBodyInStreamingErrorMessage()
    {
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(CreateResponse(HttpStatusCode.BadRequest, """{"error":{"message":"invalid tool_calls"}}"""));

        var error = await Should.ThrowAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in CreateInstance().StreamAsync(
                new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
                CancellationToken.None)) { }
        });

        error.Message.ShouldContain("invalid tool_calls");
    }

    [Fact]
    public async Task ShouldOmitToolsWhenProjectDoesNotExposeAny()
    {
        string? capturedContent = null;
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                capturedContent = request.Content!.ReadAsStringAsync(CancellationToken.None).GetAwaiter().GetResult())
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, "data: [DONE]\n\n"));

        await foreach (var _ in CreateInstance().StreamAsync(
                           new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi", Tools: []),
                           CancellationToken.None)) { }

        capturedContent.ShouldNotBeNull();
        capturedContent.ShouldNotContain("\"tools\"");
    }

    [Fact]
    public async Task ShouldReportWhatTheEndpointRefusedWithSoWaitingCanBeDecided()
    {
        var response = CreateResponse(HttpStatusCode.TooManyRequests, """{"error":{"message":"rate limited"}}""");
        response.Headers.Add("Retry-After", "7");
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);

        var error = await Should.ThrowAsync<ChatEndpointException>(async () =>
        {
            await foreach (var _ in CreateInstance().StreamAsync(
                new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
                CancellationToken.None)) { }
        });

        error.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        error.RetryAfter.ShouldBe(TimeSpan.FromSeconds(7));
        error.Message.ShouldContain("rate limited");
    }

    private OpenAiCompatibleChatCompletionClient CreateInstance(
        IChatCompletionSseParser? parser = null, IChatTransportPolicy? policy = null,
        IResourceAssetService? images = null) =>
        new(new HttpClient(_handler.Object), parser ?? new ChatCompletionSseParser(new ChatCompletionUsageReader(), new ChatTransportPolicy()), policy ?? new ChatTransportPolicy(), new ChatCompletionUsageReader(),
            new AI.Infrastructure.Chat.RateLimitHeaderReader(), new AI.Application.Usage.ConnectionRateLimits(),
            new AI.Infrastructure.Projects.SystemClock(), images ?? new Mock<IResourceAssetService>().Object);

    private sealed class DelayedParser : IChatCompletionSseParser
    {
        public async IAsyncEnumerable<ChatCompletionChunk> ParseAsync(
            Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken, Action? onStarted = null)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield break;
        }
    }

    private static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, string content) =>
        new(statusCode) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private static async Task Write(System.IO.Pipelines.Pipe pipe, string line) =>
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(line + "\n\n"), TestContext.Current.CancellationToken);
    [Fact]
    [Trait("Category", "Slow")]
    public async Task ShouldFailWhenResponseHeadersDoNotArriveInTime()
    {
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>(async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return CreateResponse(HttpStatusCode.OK, "");
            });

        await Should.ThrowAsync<ChatResponseHeadersTimeoutException>(() => CreateInstance(
            policy: new ChatTransportPolicy(responseHeadersTimeout: TimeSpan.FromMilliseconds(20))).CompleteAsync(
            new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"), CancellationToken.None));
    }

    [Fact]
    public async Task ShouldPreserveCallerCancellationWhileWaitingForHeaders()
    {
        using var cancellation = new CancellationTokenSource();
        _handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>(async (_, token) =>
            {
                cancellation.Cancel();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return CreateResponse(HttpStatusCode.OK, "");
            });

        await Should.ThrowAsync<OperationCanceledException>(() => CreateInstance().CompleteAsync(
            new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"), cancellation.Token));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task ShouldFailWhenFirstTokenDoesNotArriveInTime()
    {
        _handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(CreateResponse(HttpStatusCode.OK, ""));

        await Should.ThrowAsync<ChatFirstTokenTimeoutException>(async () =>
        {
            await foreach (var _ in CreateInstance(new DelayedParser(),
                               new ChatTransportPolicy(firstTokenTimeout: TimeSpan.FromMilliseconds(20))).StreamAsync(
                               new ChatCompletionRequest("https://llm.example/v1", "test-model", null, "Hi"),
                               CancellationToken.None)) { }
        });
    }
}
