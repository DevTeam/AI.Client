namespace AI.Application.Tests.Settings;

using AI.Application.Chats;
using AI.Application.Notifications;
using AI.Application.Projects;
using AI.Application.Runs;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Application.Users;
using AI.Contracts.Settings;
using AI.Contracts.Skills;
using AI.Domain.Users;
using Moq;
using Shouldly;
using Xunit;

public class BackgroundAssistantActivityTests
{
    private readonly AmbientUserContext _users = new();
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheTriggerUsesTheLatestActivityFromAnyClientOfTheCurrentUser()
    {
        var assistant = CreateAssistant(new BuiltInSkillCatalog(), () => Mock.Of<IChatRunDispatcher>());
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        using var scope = _users.Enter(UserId.Local);
        assistant.IsUserAvailableForReview().ShouldBeFalse();
        assistant.ReportUserActivity(new(first, 1, true));
        assistant.ReportUserActivity(new(second, 1, true));
        assistant.ReportUserActivity(new(first, 3, false));
        assistant.IsUserAvailableForReview().ShouldBeTrue();

        assistant.ReportUserActivity(new(second, 2, false));
        assistant.ReportUserActivity(new(first, 2, true));
        assistant.IsUserAvailableForReview().ShouldBeFalse();

        assistant.ReportUserActivity(new(first, 4, true));
        using (_users.Enter(new UserId(Guid.NewGuid())))
            assistant.IsUserAvailableForReview().ShouldBeFalse();
        _now += TimeSpan.FromMinutes(1);
        assistant.IsUserAvailableForReview().ShouldBeFalse();
    }

    [Fact]
    public void AReviewWithoutTheTriggerDoesNotRequireActivity()
    {
        var review = new BuiltInSkillCatalog().GetById(BackgroundAssistantChatKindPolicy.ReviewSkillId).ShouldNotBeNull();
        var catalog = new Mock<ISkillCatalog>();
        catalog.Setup(item => item.GetById(review.Id)).Returns(review with { Trigger = null });
        var assistant = CreateAssistant(catalog.Object, () => Mock.Of<IChatRunDispatcher>());
        using var scope = _users.Enter(UserId.Local);
        assistant.IsUserAvailableForReview().ShouldBeTrue();
    }

    private BackgroundAssistant CreateAssistant(ISkillCatalog catalog, Func<IChatRunDispatcher> dispatcher)
    {
        var clock = new Mock<IClock>();
        clock.SetupGet(item => item.UtcNow).Returns(() => _now);
        return new BackgroundAssistant(Mock.Of<IGlobalSettingsRepository>(), _users, _users,
            Mock.Of<IAppDataChangeSignal>(), Mock.Of<IChatService>(), dispatcher, new ConnectionChoice(),
            clock.Object, catalog, new AssistantReviewAnswer());
    }
}
