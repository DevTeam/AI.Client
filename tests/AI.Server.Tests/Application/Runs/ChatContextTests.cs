namespace AI.Application.Tests.Runs;

using AI.Application.Runs;
using AI.Application.Resources;
using AI.Contracts.Chat;
using AI.Contracts.Chats;
using AI.Contracts.Tools;
using AI.Contracts.Resources;
using Shouldly;
using Xunit;

public sealed class ChatContextTests
{
    private static readonly ToolResultCodec ToolResults = new(new ToolResultModelProjector());

    [Fact]
    public async Task RecentTurnsKeepToolAnswersWithinTheRetainedHistory()
    {
        var older = Guid.NewGuid();
        var user = Guid.NewGuid();
        var answer = Guid.NewGuid();
        var result = Guid.NewGuid();
        var next = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var chat = new ChatDetails(Guid.NewGuid(), Guid.NewGuid(), "Chat", now, now, 1, null,
            [
                new(older, null, "User", "Older observation", now),
                new(user, older, "User", "Review this", now),
                new(answer, user, "Assistant", "", now, ToolCalls: [new("ask", "mcp_app__ask_user", "{}")]),
                new(result, answer, "Tool", "{\"preference\":\"Wait until tomorrow\"}", now, ToolCallId: "ask"),
                new(next, result, "User", "New observation", now)
            ]);

        var context = await new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader())
            .BuildRecentTurnsAsync(chat, next, 2, CancellationToken.None);

        context.Select(message => message.Role).ShouldBe(["user", "assistant", "tool", "user"]);
        context.Single(message => message.Role == "tool").Content.ShouldContain("Wait until tomorrow");
    }

    [Fact]
    public void ShouldRestoreImageReturnedByToolForModelAnalysis()
    {
        var user = Guid.NewGuid();
        var assistant = Guid.NewGuid();
        var tool = Guid.NewGuid();
        var assetId = new string('a', 64);
        var result = new ToolCallResult([new ToolContent(ToolContentKind.Image, null, "image/png", null, null, assetId)],
            null, null, false, string.Empty);
        var chat = new ChatDetails(Guid.NewGuid(), Guid.NewGuid(), "Chat", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, null,
            [
                new ChatMessageView(user, null, "User", "Inspect the output", DateTimeOffset.UnixEpoch),
                new ChatMessageView(assistant, user, "Assistant", "", DateTimeOffset.UnixEpoch,
                    ToolCalls: [new ChatToolCall("call-1", "tool", "{}")]),
                new ChatMessageView(tool, assistant, "Tool", ToolResults.Write(result), DateTimeOffset.UnixEpoch,
                    ToolCallId: "call-1")
            ]);

        var context = new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader()).Build(chat, tool);

        context.Select(item => item.Role).ShouldBe(["user", "assistant", "tool", "user"]);
        context[^1].ImageAssetIds.ShouldBe([assetId]);
        context[^1].IsContextSummary.ShouldBeTrue();
    }

    [Fact]
    public void ShouldExposeReferencesToModelWithoutChangingStoredText()
    {
        var id = Guid.CreateVersion7();
        var reference = new ChatResource(Guid.CreateVersion7(), ChatResourceKind.File, "C:\\work\\code.cs");
        var chat = new ChatDetails(Guid.CreateVersion7(), Guid.CreateVersion7(), "Chat",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, null,
            [new ChatMessageView(id, null, "User", "Check this", DateTimeOffset.UnixEpoch,
                Resources: [reference])]);

        var message = new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader()).Build(chat, id).Single();

        message.Content.ShouldBe("Check this");
        message.ForModel.ShouldContain("file:");
        message.ForModel.ShouldContain("code.cs");
        message.ForModel.ShouldContain("contents not loaded");
    }

    [Fact]
    public void ShouldRepairInterruptedToolBatchInOriginalCallOrder()
    {
        var user = Guid.NewGuid();
        var assistant = Guid.NewGuid();
        var firstResult = Guid.NewGuid();
        var nextUser = Guid.NewGuid();
        var calls = new[]
        {
            new ChatToolCall("call-1", "tool", "{}"),
            new ChatToolCall("call-2", "tool", "{}"),
            new ChatToolCall("call-3", "tool", "{}")
        };
        var chat = new ChatDetails(Guid.NewGuid(), Guid.NewGuid(), "Chat", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, null,
            [
                new ChatMessageView(user, null, "User", "Start", DateTimeOffset.UnixEpoch),
                new ChatMessageView(assistant, user, "Assistant", "", DateTimeOffset.UnixEpoch, ToolCalls: calls),
                new ChatMessageView(firstResult, assistant, "Tool", "first result", DateTimeOffset.UnixEpoch, ToolCallId: "call-1"),
                new ChatMessageView(nextUser, firstResult, "User", "Urgent", DateTimeOffset.UnixEpoch)
            ]);

        var context = new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader()).Build(chat, nextUser);

        context.Select(message => message.Role).ShouldBe(["user", "assistant", "tool", "tool", "tool", "user"]);
        context.Where(message => message.Role == "tool").Select(message => message.ToolCallId)
            .ShouldBe(["call-1", "call-2", "call-3"]);
    }

    [Fact]
    public void ShouldRestoreModelProjectionForPersistedToolResults()
    {
        var user = Guid.NewGuid();
        var assistant = Guid.NewGuid();
        var tool = Guid.NewGuid();
        const string stored = """
            {"content":[{"type":"text","text":"large presentation payload"}],"structuredContent":{"exitCode":0},"_meta":{"instruction":"do not expose"},"isError":false}
            """;
        var chat = new ChatDetails(Guid.NewGuid(), Guid.NewGuid(), "Chat", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, null,
            [
                new ChatMessageView(user, null, "User", "Run", DateTimeOffset.UnixEpoch),
                new ChatMessageView(assistant, user, "Assistant", "", DateTimeOffset.UnixEpoch,
                    ToolCalls: [new ChatToolCall("call-1", "tool", "{}")]),
                new ChatMessageView(tool, assistant, "Tool", stored, DateTimeOffset.UnixEpoch, ToolCallId: "call-1")
            ]);

        var restored = new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader()).Build(chat, tool).Single(message => message.Role == "tool");

        restored.Content.ShouldBe(stored);
        restored.ForModel.ShouldBe("{\"exitCode\":0}");
        restored.ForModel.ShouldNotContain("do not expose");
        restored.ForModel.ShouldNotContain("large presentation payload");
    }

    [Theory]
    [InlineData("legacy plain-text result")]
    [InlineData("{\"unexpected\":true}")]
    public void ShouldKeepUnknownToolResultVerbatim(string stored)
    {
        var assistant = Guid.NewGuid();
        var tool = Guid.NewGuid();
        var chat = new ChatDetails(Guid.NewGuid(), Guid.NewGuid(), "Chat", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, null,
            [
                new ChatMessageView(assistant, null, "Assistant", "", DateTimeOffset.UnixEpoch,
                    ToolCalls: [new ChatToolCall("call-1", "tool", "{}")]),
                new ChatMessageView(tool, assistant, "Tool", stored, DateTimeOffset.UnixEpoch, ToolCallId: "call-1")
            ]);

        var restored = new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader()).Build(chat, tool).Single(message => message.Role == "tool");

        restored.ModelContent.ShouldBeNull();
        restored.ForModel.ShouldBe(stored);
    }

    [Fact]
    public async Task ShouldKeepTheEffectUnknownMarkerThroughTheRetainedTurnsViewAndRepair()
    {
        var user = Guid.NewGuid();
        var assistant = Guid.NewGuid();
        var answered = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var nextUser = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var chat = new ChatDetails(Guid.NewGuid(), Guid.NewGuid(), "Chat", now, now, 1, null,
            [
                new(user, null, "User", "Write", now),
                new(assistant, user, "Assistant", "", now, ToolCalls:
                [
                    new("call-1", "tool", "{}"),
                    new("call-2", "tool", "{}"),
                    new("call-3", "tool", "{}")
                ]),
                // The wording says nothing about an unknown outcome; only the field does.
                new(answered, assistant, "Tool", "{\"isError\":true,\"error\":\"not finished\"}", now,
                    ToolCallId: "call-1", EffectUnknown: true),
                // A call the history has no answer for is repaired as unknown by the context itself.
                new(missing, answered, "Tool", "{\"isError\":false,\"content\":\"ok\"}", now,
                    ToolCallId: "call-3"),
                new(nextUser, missing, "User", "Continue", now)
            ]);
        var context = new ChatContext(ToolResults, new ResourceModelProjection(), new ModelMessageHeader());
        var paths = new[]
        {
            context.Build(chat, nextUser),
            await context.BuildRecentTurnsAsync(chat, nextUser, int.MaxValue, CancellationToken.None)
        };

        foreach (var path in paths)
        {
            var tools = path.Where(message => message.Role == "tool").ToDictionary(message => message.ToolCallId!);
            tools["call-1"].EffectUnknown.ShouldBeTrue();
            tools["call-2"].EffectUnknown.ShouldBeTrue();
            tools["call-3"].EffectUnknown.ShouldBeFalse();
        }
    }
}
