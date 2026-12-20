namespace AI.Web.Tests;

using System.Reflection;
using AI.Contracts.Settings;
using AI.Web.Pages;
using AI.Web.Settings;
using Moq;
using Shouldly;
using Xunit;

/// <summary>
/// The away digest is one element of the notifications panel: it shows what finished while nobody
/// was at the app, unfolds only on request, and is closed on the Host so a later away period starts
/// a new one.
/// </summary>
public sealed class HomeAssistantDigestTests
{
    [Fact]
    public void TheDigestSummaryCountsTasksAndChangedFiles()
    {
        var digest = new AssistantDigest(Guid.NewGuid(),
        [
            new AssistantDigestItem(Guid.NewGuid(), "Refactor", 2, DateTimeOffset.UtcNow, Guid.NewGuid(), Guid.NewGuid()),
            new AssistantDigestItem(Guid.NewGuid(), "Tests", 1, DateTimeOffset.UtcNow, Guid.NewGuid(), Guid.NewGuid())
        ], DateTimeOffset.UtcNow);

        Summary(digest).ShouldBe("2 tasks finished with 3 changed files");
    }

    [Fact]
    public void AStatusDigestWithItemsIsShownAndAnEmptyOneIsNot()
    {
        var page = new Home();
        var items = new[] { new AssistantDigestItem(Guid.NewGuid(), "Refactor", 2, DateTimeOffset.UtcNow) };
        SetField(page, "_backgroundAssistant", new BackgroundAssistantStatus(true, [],
            Digest: new AssistantDigest(Guid.NewGuid(), items, DateTimeOffset.UtcNow)));
        Digest(page).ShouldNotBeNull().Items.ShouldBe(items);

        SetField(page, "_backgroundAssistant", new BackgroundAssistantStatus(true, [],
            Digest: new AssistantDigest(Guid.NewGuid(), [], DateTimeOffset.UtcNow)));
        Digest(page).ShouldBeNull();
    }

    [Fact]
    public async Task AcknowledgingTheDigestClosesItOnTheHost()
    {
        var page = new Home();
        var digest = new AssistantDigest(Guid.NewGuid(),
            [new AssistantDigestItem(Guid.NewGuid(), "Refactor", 2, DateTimeOffset.UtcNow)], DateTimeOffset.UtcNow);
        SetField(page, "_backgroundAssistant", new BackgroundAssistantStatus(true, [], Digest: digest));
        var api = new Mock<IGlobalSettingsApi>();
        Inject(page, "GlobalSettingsApi", api.Object);

        await Call(page, "AcknowledgeAssistantDigestAsync", digest);

        api.Verify(item => item.AcknowledgeAssistantDigestAsync(digest.Id, It.IsAny<CancellationToken>()), Times.Once);
        Digest(page).ShouldBeNull();
    }

    [Fact]
    public async Task AFailedAcknowledgementKeepsTheDigestVisible()
    {
        var page = new Home();
        var digest = new AssistantDigest(Guid.NewGuid(),
            [new AssistantDigestItem(Guid.NewGuid(), "Refactor", 2, DateTimeOffset.UtcNow)], DateTimeOffset.UtcNow);
        SetField(page, "_backgroundAssistant", new BackgroundAssistantStatus(true, [], Digest: digest));
        var api = new Mock<IGlobalSettingsApi>();
        api.Setup(item => item.AcknowledgeAssistantDigestAsync(digest.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("The Host is unreachable."));
        Inject(page, "GlobalSettingsApi", api.Object);

        await Call(page, "AcknowledgeAssistantDigestAsync", digest);

        Digest(page).ShouldNotBeNull().Id.ShouldBe(digest.Id);
    }

    private static AssistantDigest? Digest(Home page) =>
        (AssistantDigest?)typeof(Home).GetProperty("VisibleAssistantDigest", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(page);

    private static string? Summary(AssistantDigest digest) =>
        (string?)typeof(Home).GetMethod("AssistantDigestSummary", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [digest]);

    private static async Task Call(Home page, string name, AssistantDigest digest) =>
        await (Task)typeof(Home).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, [digest])!;

    private static void Inject(Home page, string property, object value) =>
        typeof(Home).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static void SetField(Home page, string field, object? value) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);
}
