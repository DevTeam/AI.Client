namespace AI.Infrastructure.Tests.Storage;

using AI.Domain.Chats;
using AI.Domain.Projects;
using AI.Infrastructure.Storage;
using Shouldly;
using Xunit;

public sealed class BrowserTurnTests
{
    [Fact]
    public void OnlyTheBrowserReplyKeepsItsSnapshotReference()
    {
        var now = DateTimeOffset.UtcNow;
        var chat = new ChatThread(new ChatId(Guid.NewGuid()), new ProjectId(Guid.NewGuid()), "Browser", now);
        var question = new ChatMessage(new ChatMessageId(Guid.NewGuid()), null, ChatMessageRole.User, "Browse", now);
        var answer = new ChatMessage(new ChatMessageId(Guid.NewGuid()), question.Id, ChatMessageRole.Assistant,
            "Visited", now, browserBranchId: chat.Id.Value, browserSite: "example.com");
        chat.AddMessage(question, now);
        chat.AddMessage(answer, now);
        var serializer = new ChatDocumentSerializer();

        var restored = serializer.Deserialize(serializer.Serialize(chat, 1)).Chat.Messages;

        restored.Single(item => item.Id == answer.Id).BrowserSite.ShouldBe("example.com");
        restored.Single(item => item.Id == question.Id).BrowserBranchId.ShouldBeNull();
        restored.Single(item => item.Id == answer.Id).BrowserBranchId.ShouldBe(chat.Id.Value);
    }
}
