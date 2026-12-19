namespace AI.Web.Tests;

using System.Reflection;
using AI.Contracts.Settings;
using AI.Web.Pages;
using AI.Web.Settings;
using Shouldly;
using Xunit;

public sealed class HomeAssistantRemindersTests
{
    [Fact]
    public async Task DismissingAllRemindersHidesEverySuggestionUntilReload()
    {
        var page = new Home();
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var first = new AssistantSuggestion(Guid.NewGuid(), "First", "One thing to do",
            AssistantSuggestionAction.None, projectId, chatId, branchId, ReminderId: Guid.NewGuid());
        var second = new AssistantSuggestion(Guid.NewGuid(), "Second", "Another thing to do",
            AssistantSuggestionAction.None, projectId, chatId, branchId, ReminderId: Guid.NewGuid());
        var plain = new AssistantSuggestion(Guid.NewGuid(), "Plain", "Nothing to dismiss",
            AssistantSuggestionAction.None, projectId, chatId, branchId);
        var settings = new Settings();
        SetField(page, "_backgroundAssistant", new BackgroundAssistantStatus(true, [first, second, plain]));
        Inject(page, "ClientSettings", settings);

        Reminders(page).Count.ShouldBe(2);

        await (Task)GetMethod(page, "DismissAllAssistantRemindersAsync").Invoke(page, null)!;

        Reminders(page).ShouldBeEmpty();
        settings.Current.AssistantReminders.Count.ShouldBe(2);
        settings.Current.AssistantReminders.Values.ShouldAllBe(until => until == null);
        GetField(page, "_assistantReminderWake").ShouldBeNull();
    }

    [Fact]
    public async Task ADismissedReminderIsNotOfferedAgainNorShown()
    {
        var page = new Home();
        var suggestion = new AssistantSuggestion(Guid.NewGuid(), "Title", "Message",
            AssistantSuggestionAction.None, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ReminderId: Guid.NewGuid());
        var settings = new Settings();
        SetField(page, "_backgroundAssistant", new BackgroundAssistantStatus(true, [suggestion]));
        Inject(page, "ClientSettings", settings);

        await (Task)GetMethod(page, "DeferAssistantSuggestionAsync").Invoke(page, [suggestion, null])!;

        Reminders(page).ShouldBeEmpty();
        settings.Current.AssistantReminders.ShouldHaveSingleItem().Value.ShouldBeNull();
    }

    private static List<AssistantSuggestion> Reminders(Home page)
    {
        var value = typeof(Home).GetProperty("VisibleAssistantReminders", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(page);
        return ((IEnumerable<AssistantSuggestion>)value!).ToList();
    }

    private static MethodInfo GetMethod(Home page, string name) =>
        typeof(Home).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void Inject(Home page, string property, object value) =>
        typeof(Home).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static void SetField(Home page, string field, object? value) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static object? GetField(Home page, string field) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);

    /// <summary>Client preferences in memory: the reminder map is what these tests change.</summary>
    private sealed class Settings : IClientSettingsService
    {
        public ClientSettings Current { get; private set; } = new();

        public ValueTask<ClientSettings> GetAsync() => ValueTask.FromResult(Current);

        public ValueTask<ClientSettings> UpdateAsync(Func<ClientSettings, ClientSettings> update)
        {
            Current = update(Current);
            return ValueTask.FromResult(Current);
        }
    }
}
