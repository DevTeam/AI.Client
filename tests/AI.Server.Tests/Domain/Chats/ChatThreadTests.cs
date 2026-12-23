namespace AI.Domain.Tests.Chats;

using AI.Domain.Chats;
using AI.Domain.Projects;
using AI.Domain.Resources;
using Shouldly;
using Xunit;

public class ChatThreadTests
{
    [Fact]
    public void ShouldDeleteOnlyRequestedBranchAndReparentChildren()
    {
        var chat = CreateChat();
        var root = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Root", _now);
        var branchId = Guid.CreateVersion7();
        var branch = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), root.Id, ChatMessageRole.User, "Branch", _now);
        var childId = Guid.CreateVersion7();
        var child = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), branch.Id, ChatMessageRole.User, "Child", _now);
        var abandoned = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), branch.Id, ChatMessageRole.Assistant, "Abandoned", _now);
        chat.AddMessage(root, _now);
        chat.AddMessage(branch, _now, branchId, chat.Id.Value);
        chat.AddMessage(child, _now, childId, branchId);
        chat.AddMessage(abandoned, _now, branchId);

        var parent = chat.DeleteBranch(branchId, _now);
        chat.PruneUnreachableMessages([]);

        parent.ParentBranchId.ShouldBe(chat.Id.Value);
        chat.Branches.Select(item => item.Id).ShouldBe([chat.Id.Value, childId], ignoreOrder: true);
        chat.Branches.Single(item => item.Id == childId).ParentBranchId.ShouldBe(chat.Id.Value);
        chat.GetBranch(child.Id).Select(item => item.Content).ShouldBe(["Root", "Branch", "Child"]);
        chat.Messages.ShouldNotContain(message => message.Id == abandoned.Id);
    }

    [Fact]
    public void ShouldRewindBranchAndLeaveTheAbandonedTailUnreachable()
    {
        var chat = CreateChat();
        var question = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now);
        var truncated = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.Assistant, "Half", _now, true);
        chat.AddMessage(question, _now);
        chat.AddMessage(truncated, _now);
        var revision = chat.Branches.Single(branch => branch.Id == chat.Id.Value).Revision;

        chat.RewindBranchTo(chat.Id.Value, question.Id, _now).ShouldBeTrue();
        chat.PruneUnreachableMessages([]);

        chat.Branches.Single(branch => branch.Id == chat.Id.Value).HeadMessageId.ShouldBe(question.Id);
        chat.Branches.Single(branch => branch.Id == chat.Id.Value).Revision.ShouldBe(revision + 1);
        chat.Messages.ShouldNotContain(message => message.Id == truncated.Id);
        chat.RewindBranchTo(chat.Id.Value, question.Id, _now).ShouldBeFalse();
    }

    [Fact]
    public void ShouldRefuseToRewindPastTheBranchRoot()
    {
        var chat = CreateChat();
        var root = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Root", _now);
        var branchId = Guid.CreateVersion7();
        var forked = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), root.Id, ChatMessageRole.User, "Forked", _now);
        chat.AddMessage(root, _now);
        chat.AddMessage(forked, _now, branchId, chat.Id.Value);

        // A branch whose root is no longer an ancestor of its head cannot be loaded back, so the
        // rewind is refused rather than written.
        Should.Throw<AI.Domain.Common.DomainException>(() => chat.RewindBranchTo(branchId, root.Id, _now));
    }

    [Fact]
    public void ShouldRenameBranch()
    {
        var chat = CreateChat();
        var message = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now);
        chat.AddMessage(message, _now, message.Id.Value);

        chat.RenameBranch(message.Id, "  Alternative  ", _now);

        chat.Branches.Single(branch => branch.Id == message.Id.Value).Title.ShouldBe("Alternative");
    }

    [Theory]
    [InlineData("", null, "Message comments", true)]
    [InlineData("Prompt", "  ", "Prompt", true)]
    [InlineData("", " Explicit ", "Explicit", false)]
    public void ShouldGiveNewBranchesAUsableTitle(string content, string? explicitTitle, string title, bool pending)
    {
        var chat = CreateChat();
        var message = new ChatMessage(new ChatMessageId(Guid.NewGuid()), null, ChatMessageRole.User, content, _now,
            resources: [new ChatResource(Guid.NewGuid(), ChatResourceKind.Review, "", ReviewKind: ChatReviewKind.Message)]);
        chat.AddMessage(message, _now, message.Id.Value, branchTitle: explicitTitle);

        var branch = chat.Branches.Single(item => item.Id == message.Id.Value);
        branch.Title.ShouldBe(title);
        branch.AutoTitlePending.ShouldBe(pending);
        chat.RenameBranch(message.Id, "My title", _now);
        chat.ApplyAutomaticBranchTitle(branch.Id, "Model title", _now).ShouldBeFalse();
        chat.Branches.Single(item => item.Id == branch.Id).Title.ShouldBe("My title");
    }

    [Fact]
    public void ShouldGiveATeammateTheColourReservedWhenItsForkWasAccepted()
    {
        var chat = CreateChat();
        var root = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Team charter", _now);
        chat.AddMessage(root, _now);
        var ada = Guid.CreateVersion7();
        var bo = Guid.CreateVersion7();

        // Teammates are accepted in one order, but each fork is written by its own run's worker,
        // so the branches reach the chat in whichever order the workers get there. The colour has
        // to follow the submission, not the write, or the same two teammates swap swatches between
        // runs. Here Bo is written first and Ada second, and each keeps the colour it was given.
        chat.AddMessage(new ChatMessage(new ChatMessageId(bo), root.Id, ChatMessageRole.User, "You are Bo.", _now),
            _now, bo, chat.Id.Value, branchMember: new ChatBranchMember("Bo", "Tests", "amber"));
        chat.AddMessage(new ChatMessage(new ChatMessageId(ada), root.Id, ChatMessageRole.User, "You are Ada.", _now),
            _now, ada, chat.Id.Value, branchMember: new ChatBranchMember("Ada", "Backend", "teal"));

        chat.Branches.Single(branch => branch.Id == bo).Member.ShouldBe(new ChatBranchMember("Bo", "Tests", "amber"));
        chat.Branches.Single(branch => branch.Id == ada).Member.ShouldBe(new ChatBranchMember("Ada", "Backend", "teal"));
    }

    [Fact]
    public void ShouldGiveATeammateWithoutAReservedColourTheMostDistinctFreeSwatch()
    {
        var chat = CreateChat();
        var root = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Team charter", _now);
        chat.AddMessage(root, _now);
        var ada = Guid.CreateVersion7();
        var bo = Guid.CreateVersion7();

        chat.AddMessage(new ChatMessage(new ChatMessageId(ada), root.Id, ChatMessageRole.User, "You are Ada.", _now),
            _now, ada, chat.Id.Value, branchMember: new ChatBranchMember("Ada", "Backend", "amber"));
        chat.AddMessage(new ChatMessage(new ChatMessageId(bo), root.Id, ChatMessageRole.User, "You are Bo.", _now),
            _now, bo, chat.Id.Value, branchMember: new ChatBranchMember("Bo", "Tests", string.Empty));

        chat.Branches.Single(branch => branch.Id == bo).Member!.Color.ShouldBe("indigo");
    }

    [Fact]
    public void ShouldKeepAnEmojiIntactWhenTruncatingAProvisionalTitle()
    {
        var chat = CreateChat();
        var prefix = new string('a', 47);
        var message = new ChatMessage(new ChatMessageId(Guid.NewGuid()), null, ChatMessageRole.User, prefix + "😀", _now);
        chat.AddMessage(message, _now, message.Id.Value);

        chat.Branches.Single(item => item.Id == message.Id.Value).Title.ShouldBe(prefix);
    }

    private readonly DateTimeOffset _now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShouldReturnMessagesOnSelectedBranchOnly()
    {
        // Given
        var chat = CreateChat();
        var root = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now);
        var firstReply = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), root.Id, ChatMessageRole.Assistant, "First", _now);
        var secondReply = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), root.Id, ChatMessageRole.Assistant, "Second", _now);
        chat.AddMessage(root, _now);
        chat.AddMessage(firstReply, _now);
        chat.AddMessage(secondReply, _now);

        // When
        var branch = chat.GetBranch(secondReply.Id);

        // Then
        branch.Select(item => item.Content).ShouldBe(["Question", "Second"]);
    }

    [Fact]
    public void ShouldRejectMessageWithUnknownParent()
    {
        // Given
        var chat = CreateChat();
        var message = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), new ChatMessageId(Guid.CreateVersion7()), ChatMessageRole.User, "Question", _now);

        // When
        // ReSharper disable once ConvertToLocalFunction
        var action = () => chat.AddMessage(message, _now, message.Id.Value);

        // Then
        Should.Throw<Exception>(action);
    }

    [Fact]
    public void ShouldTrimRenamedChatTitle()
    {
        var chat = CreateChat();

        chat.Rename("  Renamed chat  ", _now.AddMinutes(1));

        chat.Title.ShouldBe("Renamed chat");
        chat.UpdatedAt.ShouldBe(_now.AddMinutes(1));
    }

    [Fact]
    public void ShouldRejectEmptyChatTitle()
    {
        var chat = CreateChat();

        // ReSharper disable once ConvertToLocalFunction
        var action = () => chat.Rename(" ", _now.AddMinutes(1));

        Should.Throw<Exception>(action);
        chat.Title.ShouldBe("Chat");
    }

    [Fact]
    public void ShouldMoveBranchRootWhenTheRootMessageItselfIsReplaced()
    {
        var chat = CreateChat();
        var question = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now);
        chat.AddMessage(question, _now);
        var forkId = Guid.CreateVersion7();
        var forked = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.User, "Forked", _now);
        chat.AddMessage(forked, _now, forkId, chat.Id.Value);
        var replacement = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.User, "Edited", _now);

        chat.ReplaceInBranch(forkId, forked.Id, replacement, _now);

        var branch = chat.Branches.Single(item => item.Id == forkId);
        branch.HeadMessageId.ShouldBe(replacement.Id);
        branch.RootMessageId.ShouldBe(replacement.Id);
        // The invariant RestoreBranches enforces: a branch root has to stay an ancestor of its head.
        chat.GetBranch(branch.HeadMessageId).ShouldContain(message => message.Id == branch.RootMessageId);
    }

    [Fact]
    public void ShouldKeepBranchRootWhenAMessageBelowTheRootIsReplaced()
    {
        var chat = CreateChat();
        var question = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now);
        chat.AddMessage(question, _now);
        var forkId = Guid.CreateVersion7();
        var forked = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.User, "Forked", _now);
        chat.AddMessage(forked, _now, forkId, chat.Id.Value);
        var answer = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), forked.Id, ChatMessageRole.Assistant, "Answer", _now);
        chat.AddMessage(answer, _now, forkId);
        var replacement = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), forked.Id, ChatMessageRole.Assistant, "Redone", _now);

        chat.ReplaceInBranch(forkId, answer.Id, replacement, _now);

        var branch = chat.Branches.Single(item => item.Id == forkId);
        branch.HeadMessageId.ShouldBe(replacement.Id);
        branch.RootMessageId.ShouldBe(forked.Id);
    }

    [Fact]
    public void ShouldReloadAChatWhoseForkRootWasReplaced()
    {
        var chat = CreateChat();
        var question = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now);
        chat.AddMessage(question, _now);
        var forkId = Guid.CreateVersion7();
        var forked = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.User, "Forked", _now);
        chat.AddMessage(forked, _now, forkId, chat.Id.Value);
        var replacement = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.User, "Edited", _now);
        chat.ReplaceInBranch(forkId, forked.Id, replacement, _now);

        // RestoreBranches is the load-time gate that rejected the chat written by the old
        // ReplaceInBranch; feeding it the branches we just produced is the crash, reproduced.
        // ReSharper disable once ConvertToLocalFunction
        var action = () => chat.RestoreBranches(chat.Branches.ToArray());

        Should.NotThrow(action);
    }

    [Fact]
    public void ShouldNotCountToolTrafficAsActivity()
    {
        var chat = CreateChat();
        var question = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Question", _now.AddMinutes(1));
        var call = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), question.Id, ChatMessageRole.Assistant, string.Empty,
            _now.AddMinutes(2), toolCalls: [new ChatToolCall("call", "read", "{}")]);
        var result = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), call.Id, ChatMessageRole.Tool, "Done",
            _now.AddMinutes(3), toolCallId: "call");
        var answer = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), result.Id, ChatMessageRole.Assistant, "Answer", _now.AddMinutes(4));

        chat.AddMessage(question, _now.AddMinutes(1));
        chat.AddMessage(call, _now.AddMinutes(2));
        chat.AddMessage(result, _now.AddMinutes(3));

        chat.LastActivityAt.ShouldBe(_now.AddMinutes(1));
        chat.UpdatedAt.ShouldBe(_now.AddMinutes(3));

        chat.AddMessage(answer, _now.AddMinutes(4));

        chat.LastActivityAt.ShouldBe(_now.AddMinutes(4));
    }

    [Fact]
    public void ShouldKeepFirstPinTimeWhenMovingAPinnedChat()
    {
        var chat = CreateChat();

        chat.Pin("V", _now.AddMinutes(1));
        chat.Pin("k", _now.AddMinutes(2));

        chat.PinOrder.ShouldBe("k");
        chat.PinnedAt.ShouldBe(_now.AddMinutes(1));
        chat.LastActivityAt.ShouldBe(_now);

        chat.Unpin(_now.AddMinutes(3));

        chat.PinOrder.ShouldBeNull();
        chat.PinnedAt.ShouldBeNull();
    }

    [Fact]
    public void ShouldPaintAChatAndItsBranchesInSwatchesOfTheirOwn()
    {
        var chat = CreateChat();
        var root = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), null, ChatMessageRole.User, "Root", _now);
        var branchId = Guid.CreateVersion7();
        var forked = new ChatMessage(new ChatMessageId(Guid.CreateVersion7()), root.Id, ChatMessageRole.User, "Forked", _now);
        chat.AddMessage(root, _now);
        chat.AddMessage(forked, _now, branchId, chat.Id.Value);
        var branchRevision = chat.Branches.Single(branch => branch.Id == branchId).Revision;

        chat.SetColor("Teal", _now.AddMinutes(1));
        chat.SetBranchColor(branchId, "amber", _now.AddMinutes(2));

        // The palette's spelling is what is stored, so every place that draws it hands the same
        // var(--accent-swatch-…) to the stylesheet.
        chat.Color.ShouldBe("teal");
        chat.Branches.Single(branch => branch.Id == branchId).Color.ShouldBe("amber");
        chat.Branches.Single(branch => branch.Id == branchId).Revision.ShouldBe(branchRevision + 1);
        // A branch never takes the chat's colour: clearing it leaves an ordinary branch icon.
        chat.Branches.Single(branch => branch.Id == chat.Id.Value).Color.ShouldBeNull();

        chat.SetBranchColor(branchId, null, _now.AddMinutes(3));

        chat.Branches.Single(branch => branch.Id == branchId).Color.ShouldBeNull();
        chat.Color.ShouldBe("teal");
    }

    [Fact]
    public void ShouldRefuseAColourThatIsNotAnAccentSwatch()
    {
        var chat = CreateChat();

        // Only the swatches the palette has can reach a style, so another colour is refused
        // rather than stored and dropped later.
        Should.Throw<AI.Domain.Common.DomainException>(() => chat.SetColor("#ff0000", _now));
        Should.Throw<AI.Domain.Common.DomainException>(() => chat.SetBranchColor(chat.Id.Value, "scarlet", _now));
        chat.Color.ShouldBeNull();
    }

    [Fact]
    public void TeamShouldUseEveryAccentBeforeRepeating()
    {
        var names = AI.Contracts.Themes.AppThemeState.Accents;
        ChatBranchMember.Colors.ShouldBe(names);
        var worn = new List<string>();
        foreach (var _ in names)
        {
            var next = ChatBranchMember.Next(worn);
            names.ShouldContain(next);
            worn.ShouldNotContain(next);
            ChatBranchMember.Next(worn.AsEnumerable().Reverse()).ShouldBe(next);
            worn.Add(next);
        }

        worn[0].ShouldBe("teal");
        worn[1].ShouldBe("pink");
        names.ShouldContain(ChatBranchMember.Next(worn));
    }

    private ChatThread CreateChat() => new(
        new ChatId(Guid.CreateVersion7()),
        new ProjectId(Guid.CreateVersion7()),
        "Chat",
        _now);
}
