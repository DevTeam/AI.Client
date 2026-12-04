namespace AI.Web.Pages;

using AI.Contracts.Runs;
using AI.Contracts.Settings;
using Microsoft.JSInterop;

public partial class Home
{
    private BackgroundAssistantStatus _backgroundAssistant = new(false, []);
    private long _assistantRefresh;
    private IReadOnlyDictionary<string, DateTimeOffset?> _assistantReminders = new Dictionary<string, DateTimeOffset?>();
    private DateTimeOffset? _assistantReminderWake;
    private readonly Guid _assistantActivityClientId = Guid.NewGuid();
    private long _assistantActivitySequence;
    private IJSObjectReference? _assistantActivitySubscription;
    private bool _attachingAssistantActivity;

    private async Task AttachAssistantActivityAsync()
    {
        if (_attachingAssistantActivity || _assistantActivitySubscription is not null || _runEventsModule is null
            || _dotNetReference is null || _backgroundAssistant.UserIdleSeconds is not { } idleSeconds) return;
        _attachingAssistantActivity = true;
        try
        {
            _assistantActivitySubscription = await _runEventsModule.InvokeAsync<IJSObjectReference>(
                "watchUserActivity", _dotNetReference, idleSeconds);
        }
        catch (JSException)
        {
            // A later settings refresh can attach after the browser connection returns.
        }
        finally
        {
            _attachingAssistantActivity = false;
        }
    }

    [JSInvokable]
    public async Task OnUserActivityChanged(bool active)
    {
        if (!_backgroundAssistant.Enabled) return;
        var report = new UserActivityReport(_assistantActivityClientId, ++_assistantActivitySequence, active);
        try
        {
            await GlobalSettingsApi.ReportUserActivityAsync(report, CancellationToken.None);
        }
        catch (HttpRequestException)
        {
            // A renewed lease will be sent when the Host can be reached again.
        }
    }

    private async Task RefreshBackgroundAssistantAsync()
    {
        var refresh = ++_assistantRefresh;
        try
        {
            var status = await GlobalSettingsApi.GetBackgroundAssistantAsync(CancellationToken.None);
            if (refresh == _assistantRefresh)
            {
                _backgroundAssistant = status;
                SetAssistantReminderWake();
                await AttachAssistantActivityAsync();
            }
        }
        catch (HttpRequestException)
        {
            // The run event stream reports an unreachable Host.
        }
    }

    private IEnumerable<AssistantSuggestion> VisibleAssistantSuggestions => _backgroundAssistant.Suggestions
        .Where(suggestion => ReminderKey(suggestion) is not { } key
            || !_assistantReminders.TryGetValue(key, out var until) || until <= DateTimeOffset.UtcNow)
        .Where(suggestion => suggestion.PromptId is not { } promptId || suggestion.ChatId is { } chatId
            && suggestion.BranchId is { } branchId && GetRun(chatId, branchId)?.PendingPrompt?.Id == promptId);

    private static string? ReminderKey(AssistantSuggestion suggestion) => suggestion.ReminderId is { } id
        ? FormattableString.Invariant($"{suggestion.ProjectId:D}/{suggestion.ChatId:D}/{suggestion.BranchId:D}/{id:D}") : null;

    private async Task DeferAssistantSuggestionAsync(AssistantSuggestion suggestion, DateTimeOffset? until)
    {
        if (ReminderKey(suggestion) is not { } key) return;
        var saved = await ClientSettings.UpdateAsync(current =>
        {
            var now = DateTimeOffset.UtcNow;
            var reminders = current.AssistantReminders.Where(item => item.Key != key
                && (item.Value is null || item.Value > now)).TakeLast(255)
                .ToDictionary(item => item.Key, item => item.Value);
            reminders[key] = until;
            return current with { AssistantReminders = reminders };
        });
        _assistantReminders = saved.AssistantReminders;
        SetAssistantReminderWake();
    }

    private void SetAssistantReminderWake()
    {
        var now = DateTimeOffset.UtcNow;
        _assistantReminderWake = _backgroundAssistant.Suggestions.Select(ReminderKey).OfType<string>()
            .Select(key => _assistantReminders.GetValueOrDefault(key)).Where(date => date > now).Min();
    }

    private Task ActOnAssistantSuggestionAsync(AssistantSuggestion suggestion) => suggestion.Action switch
    {
        AssistantSuggestionAction.OpenConnection when suggestion.ConnectionId is { } id => EditChatConnectionAsync(id),
        AssistantSuggestionAction.OpenChat or AssistantSuggestionAction.OpenQuestion => NavigateToTargetAsync(new WorkspaceTarget(suggestion.ProjectId,
            suggestion.ChatId, suggestion.BranchId, null, false)),
        AssistantSuggestionAction.Resume when suggestion.ChatId is { } chatId && suggestion.BranchId is { } branchId
            => RunQueueCommandAsync(() => ChatRunsApi.ResumeAsync(suggestion.ProjectId, chatId, branchId,
                Guid.CreateVersion7(), CancellationToken.None)),
        _ => Task.CompletedTask
    };

    private static string? AssistantActionLabel(AssistantSuggestionAction action) => action switch
    {
        AssistantSuggestionAction.OpenConnection => "Open connection settings",
        AssistantSuggestionAction.OpenChat => "Open chat",
        AssistantSuggestionAction.OpenQuestion => "Open question",
        AssistantSuggestionAction.Resume => "Resume",
        _ => null
    };
}
