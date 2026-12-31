namespace AI.Infrastructure.Tests.Chat;

using AI.Application.Chat;
using AI.Infrastructure.Chat;
using Shouldly;
using System.Text;
using System.Text.Json;
using Xunit;

public class ChatCompletionSseParserTruncatedToolCallTests
{
    [Fact]
    public async Task ShouldRejectTruncatedWriteFileArgumentsWhenFinishSaysToolCalls()
    {
        // A provider stops streaming in the middle of a large write_file argument and still sends
        // finish_reason=tool_calls. The assembled argument string is cut mid-string, so the call
        // must never reach the tool: it is reported as an interrupted stream the agent can retry.
        var payload = new string('a', 20000);
        var json = JsonSerializer.Serialize(new { path = @"C:\tmp\LINZA.ASM", content = payload });
        var args = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(json))[..15000];
        var sse = "data: " + JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new { delta = new { tool_calls = new[]
                {
                    new { index = 0, id = "one", function = new { name = "write_file", arguments = args } }
                } } }
            }
        }) + "\n\n"
                  + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));

        await Should.ThrowAsync<ChatStreamInterruptedException>(async () =>
        {
            await foreach (var _ in new ChatCompletionSseParser(new ChatCompletionUsageReader(), new ChatTransportPolicy())
                               .ParseAsync(stream, CancellationToken.None)) { }
        });
    }

    [Fact]
    public async Task ShouldRejectTruncatedArgumentsEvenWhenTheCallHasNoNameYet()
    {
        // The same cut stream, but the call arrived without a function name: the completeness
        // check must still report an interrupted stream so the step is retried, not fail with an
        // invalid tool call identity.
        var payload = new string('a', 20000);
        var json = JsonSerializer.Serialize(new { path = @"C:\tmp\LINZA.ASM", content = payload });
        var args = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(json))[..15000];
        var sse = "data: " + JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new { delta = new { tool_calls = new[]
                {
                    new { index = 0, id = "one", function = new { arguments = args } }
                } } }
            }
        }) + "\n\n"
                  + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));

        await Should.ThrowAsync<ChatStreamInterruptedException>(async () =>
        {
            await foreach (var _ in new ChatCompletionSseParser(new ChatCompletionUsageReader(), new ChatTransportPolicy())
                               .ParseAsync(stream, CancellationToken.None)) { }
        });
    }
}
