namespace AI.Application.Tests.Resources;

using AI.Application.Chats;
using AI.Application.Resources;
using AI.Contracts.Chats;
using AI.Contracts.Resources;
using AI.Contracts.Workspace;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Tests.Storage;
using Moq;
using Shouldly;
using Xunit;

public sealed class ReviewServiceTests
{
    [Fact]
    public async Task ListingReviewsDoesNotLoadTheChatTranscript()
    {
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var chats = new Mock<IChatService>();
        chats.Setup(item => item.ExistsAsync(projectId, chatId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var repository = new Mock<IReviewRepository>();
        repository.Setup(item => item.ListAsync(projectId, chatId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new ReviewService(chats.Object, repository.Object, new UnifiedDiff());

        (await service.ListAsync(projectId, chatId, TestContext.Current.CancellationToken)).ShouldBeEmpty();
        chats.Verify(item => item.GetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ShouldPersistMessageReviewCommentsAndAllowRemovingTheLastOne()
    {
        var token = TestContext.Current.CancellationToken;
        var root = @"C:\data\reviews";
        var files = new MemoryFileSystem();
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var chat = new ChatDetails(chatId, projectId, "Chat", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, null,
            [new ChatMessageView(sourceId, null, "User", "Check this text", DateTimeOffset.UnixEpoch)]);
        var chats = new Mock<IChatService>();
        chats.Setup(item => item.GetReviewSourceAsync(projectId, chatId, sourceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(chat.Messages[0]);
        chats.Setup(item => item.ExistsAsync(projectId, chatId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(item => item.RootDirectory).Returns(root);
        using var repository = new JsonReviewRepository(location.Object, files);
        var service = new ReviewService(chats.Object, repository, new UnifiedDiff());
        var comment = new MessageReviewComment(Guid.NewGuid(), 6, 10, "this", "Clarify this.");

        var request = new CreateReviewRequest(sourceId, "Message review", [], ChatReviewKind.Message, [comment]);
        await Should.ThrowAsync<ArgumentException>(() => service.CreateAsync(projectId, chatId, request with { Name = null! }, token));

        var created = await service.CreateAsync(projectId, chatId, request, token);
        created.Kind.ShouldBe(ChatReviewKind.Message);
        chats.Verify(item => item.GetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        created.MessageComments!.ShouldHaveSingleItem().ShouldBe(comment);
        var update = new UpdateReviewRequest(created.Name, [], [], created.Revision, []);
        await Should.ThrowAsync<ArgumentException>(() => service.UpdateAsync(projectId, chatId, created.Id, update with { Name = null! }, token));

        var empty = await service.UpdateAsync(projectId, chatId, created.Id, update, token);
        empty!.MessageComments.ShouldBeEmpty();
        (await service.ListAsync(projectId, chatId, token)).ShouldHaveSingleItem()
            .MessageComments.ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentException>(() => service.UpdateAsync(projectId, chatId, created.Id,
            new UpdateReviewRequest(created.Name, [], [], empty.Revision,
                [comment with { End = 11 }]), token));
    }

    [Fact]
    public async Task ShouldPersistMutableReviewAndRejectAnchorsOutsideSavedDiff()
    {
        var token = TestContext.Current.CancellationToken;
        var root = @"C:\data\reviews";
        var files = new MemoryFileSystem();
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var file = new FileChange("src/file.cs", FileChangeKind.Modified, 1, 1,
            Diff: "@@ -2,1 +2,1 @@\n-old\n+new");
        var chat = new ChatDetails(chatId, projectId, "Chat", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, null,
            [new ChatMessageView(sourceId, null, "Assistant", "Done", DateTimeOffset.UnixEpoch,
                WorkspaceChanges: new WorkspaceChangeSet([file], 1, 1))]);
        var currentChat = chat;
        var chats = new Mock<IChatService>();
        chats.Setup(item => item.GetReviewSourceAsync(projectId, chatId, sourceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => currentChat.Messages.Count > 0 ? currentChat.Messages[0] : null);
        chats.Setup(item => item.ExistsAsync(projectId, chatId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var otherChatId = Guid.NewGuid();
        chats.Setup(item => item.GetReviewSourceAsync(projectId, otherChatId, sourceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(chat.Messages[0]);
        chats.Setup(item => item.ExistsAsync(projectId, otherChatId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(item => item.RootDirectory).Returns(root);
        using var repository = new JsonReviewRepository(location.Object, files);
        var service = new ReviewService(chats.Object, repository, new UnifiedDiff());

        var created = await service.CreateAsync(projectId, chatId,
            new CreateReviewRequest(sourceId, "Check behavior", [file.Path]), token);
        created.SourceChanges!.Files.ShouldHaveSingleItem().ShouldBe(file);
        var comment = new ReviewComment(Guid.NewGuid(), file.Path, null, null, 2, 2, "Please fix this.");
        var updated = await service.UpdateAsync(projectId, chatId, created.Id,
            new UpdateReviewRequest("Renamed", [file.Path], [comment], created.Revision), token);

        updated!.Name.ShouldBe("Renamed");
        updated.Comments.ShouldHaveSingleItem().ShouldBe(comment);
        var createdWithComment = await service.CreateAsync(projectId, chatId,
            new CreateReviewRequest(sourceId, "Direct comment", [file.Path], Comments: [comment]), token);
        createdWithComment.Comments.ShouldHaveSingleItem().ShouldBe(comment);
        await Should.ThrowAsync<ArgumentException>(() => service.CreateAsync(projectId, chatId,
            new CreateReviewRequest(sourceId, "Invalid comment", [file.Path],
                Comments: [comment with { NewStart = 500, NewEnd = 500 }]), token));
        chats.Setup(item => item.RemoveReviewReferencesAsync(projectId, chatId, createdWithComment.Id,
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        (await service.DeleteAsync(projectId, chatId, createdWithComment.Id, token)).ShouldBeTrue();
        var restored = (await service.ListAsync(projectId, chatId, token)).ShouldHaveSingleItem();
        restored.Id.ShouldBe(updated.Id);
        restored.Name.ShouldBe("Renamed");
        restored.Files.ShouldBe([file.Path]);
        restored.Comments.ShouldHaveSingleItem().ShouldBe(comment);
        restored.SourceChanges.ShouldBeNull();
        var fullReview = await service.GetAsync(projectId, chatId, restored.Id, token);
        fullReview!.SourceChanges!.Files.ShouldHaveSingleItem().ShouldBe(file);
        (await service.ListAsync(projectId, otherChatId, token)).ShouldBeEmpty();
        currentChat = chat with { Messages = [] };
        (await service.GetAsync(projectId, chatId, created.Id, token))!.SourceChanges!.Files
            .ShouldHaveSingleItem().ShouldBe(file);
        var afterPruning = await service.UpdateAsync(projectId, chatId, created.Id,
            new UpdateReviewRequest("After pruning", [file.Path], [comment], updated.Revision), token);
        afterPruning!.Name.ShouldBe("After pruning");
        await Should.ThrowAsync<ArgumentException>(() => service.UpdateAsync(projectId, chatId, created.Id,
            new UpdateReviewRequest("Renamed", [file.Path], [comment with { NewStart = 500, NewEnd = 500 }],
                afterPruning.Revision), token));
        await Should.ThrowAsync<InvalidOperationException>(() => service.UpdateAsync(projectId, chatId, created.Id,
            new UpdateReviewRequest("Stale", [file.Path], [comment], created.Revision), token));
        chats.Setup(item => item.RemoveReviewReferencesAsync(projectId, chatId, created.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        (await service.DeleteAsync(projectId, chatId, created.Id, token)).ShouldBeTrue();
        chats.Verify(item => item.RemoveReviewReferencesAsync(projectId, chatId, created.Id,
            It.IsAny<CancellationToken>()), Times.Once);
        (await service.ListAsync(projectId, chatId, token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ShouldProjectCurrentReviewWithoutChangingStoredMessage()
    {
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();
        var reference = new ChatResource(reviewId, ChatResourceKind.Review, string.Empty, "Old name");
        var review = new ChatReview(reviewId, projectId, chatId, "Current name", Guid.NewGuid(),
            DateTimeOffset.UnixEpoch, ["src/file.cs"],
            [new ReviewComment(Guid.NewGuid(), "src/file.cs", null, null, 3, 3, "Updated comment")],
            DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, 4);
        var reviews = new Mock<IReviewService>();
        reviews.Setup(item => item.ListAsync(projectId, chatId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([review]);

        var projected = await new ResourceModelProjection(reviews.Object).ProjectAsync(projectId, chatId,
            "Please fix", [reference], TestContext.Current.CancellationToken);

        projected.ShouldContain("Current name");
        projected.ShouldContain("Updated comment");
        projected.ShouldContain("new lines 3-3");
        reference.Name.ShouldBe("Old name");
    }

    [Fact]
    public async Task ShouldProjectMessageReviewCommentsWhenExplicitlyAttached()
    {
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();
        var review = new ChatReview(reviewId, projectId, chatId, "Text review", Guid.NewGuid(),
            DateTimeOffset.UnixEpoch, [], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1,
            ChatReviewKind.Message,
            [new MessageReviewComment(Guid.NewGuid(), 0, 4, "Text", "Please clarify.")]);
        var reviews = new Mock<IReviewService>();
        reviews.Setup(item => item.ListAsync(projectId, chatId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([review]);

        var projected = await new ResourceModelProjection(reviews.Object).ProjectAsync(projectId, chatId,
            "Consider this comment", [new ChatResource(reviewId, ChatResourceKind.Review, string.Empty,
                review.Name, ChatReviewKind.Message)], TestContext.Current.CancellationToken);

        projected.ShouldContain("message review");
        projected.ShouldContain("Please clarify.");
        projected.ShouldContain("Text");
    }

    [Fact]
    public async Task ShouldOmitReviewsEmptiedAfterTheyWereAttached()
    {
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var messageReview = new ChatReview(Guid.NewGuid(), projectId, chatId, "Text review", Guid.NewGuid(),
            DateTimeOffset.UnixEpoch, [], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 2,
            ChatReviewKind.Message, []);
        var diffReview = new ChatReview(Guid.NewGuid(), projectId, chatId, "Diff review", Guid.NewGuid(),
            DateTimeOffset.UnixEpoch, ["src/file.cs"], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 2);
        var reviews = new Mock<IReviewService>();
        reviews.Setup(item => item.ListAsync(projectId, chatId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([messageReview, diffReview]);

        var projected = await new ResourceModelProjection(reviews.Object).ProjectAsync(projectId, chatId,
            "Please fix", [new ChatResource(messageReview.Id, ChatResourceKind.Review, string.Empty,
                messageReview.Name, ChatReviewKind.Message),
                new ChatResource(diffReview.Id, ChatResourceKind.Review, string.Empty, diffReview.Name)],
            TestContext.Current.CancellationToken);

        projected.ShouldBe("Please fix");
    }
}
