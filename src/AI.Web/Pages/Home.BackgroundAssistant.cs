namespace AI.Web.Pages;

using AI.Contracts.Runs;
using AI.Contracts.Settings;
using Microsoft.JSInterop;

public partial class Home
{
    private BackgroundAssistantStatus _backgroundAssistant = new(false, []);
    private long _assistantRefresh;
    private bool _assistantDigestExpanded;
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
                if (_backgroundAssistant.Digest?.Id != status.Digest?.Id) _assistantDigestExpanded = false;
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

    /// <summary>
    /// The suggestions on screen that can still be dismissed as reminders, so the drawer offers to
    /// hide them all at once exactly while some of them are there to hide.
    /// </summary>
    private IReadOnlyList<AssistantSuggestion> VisibleAssistantReminders => VisibleAssistantSuggestions
        .Where(suggestion => suggestion.ReminderId is not null)
        .ToList();

    /// <summary>
    /// The away digest: quiet work that finished while no client was active. It is one element of
    /// the notifications panel that unfolds into its tasks, never a card per run.
    /// </summary>
    private AssistantDigest? VisibleAssistantDigest => _backgroundAssistant.Digest is { Items.Count: > 0 } digest ? digest : null;

    private static string AssistantDigestSummary(AssistantDigest digest)
    {
        var tasks = digest.Items.Count;
        var files = digest.Items.Sum(item => item.ChangedFiles);
        return $"{tasks} {(tasks == 1 ? "task" : "tasks")} finished with {files} changed {(files == 1 ? "file" : "files")}";
    }

    private static string AssistantDigestItemNote(AssistantDigestItem item)
    {
        var files = $"{item.ChangedFiles} changed {(item.ChangedFiles == 1 ? "file" : "files")}";
        return $"{files} · {item.At.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture)}";
    }

    private async Task OpenAssistantDigestItemAsync(AssistantDigestItem item)
    {
        if (item.ChatId is not { } chatId) return;
        await NavigateToTargetAsync(new WorkspaceTarget(item.ProjectId, chatId, item.BranchId, null, false));
    }

    private async Task AcknowledgeAssistantDigestAsync(AssistantDigest digest)
    {
        try
        {
            await GlobalSettingsApi.AcknowledgeAssistantDigestAsync(digest.Id, CancellationToken.None);
        }
        catch (HttpRequestException)
        {
            return;
        }
        if (_backgroundAssistant.Digest?.Id == digest.Id)
            _backgroundAssistant = _backgroundAssistant with { Digest = null };
        _assistantDigestExpanded = false;
    }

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

    /// <summary>
    /// Dismisses every reminder at once, which is the drawer's "Dismiss all reminders": one write
    /// keeps the stored reminders bounded, as the single ones do.
    /// </summary>
    private async Task DismissAllAssistantRemindersAsync()
    {
        var keys = VisibleAssistantReminders.Select(ReminderKey).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0) return;
        var saved = await ClientSettings.UpdateAsync(current =>
        {
            var now = DateTimeOffset.UtcNow;
            var reminders = current.AssistantReminders.Where(item => !keys.Contains(item.Key)
                && (item.Value is null || item.Value > now)).TakeLast(255)
                .ToDictionary(item => item.Key, item => item.Value);
            // A dismissed reminder is stored as null so it stays hidden after a reload.
            foreach (var key in keys) reminders[key] = null;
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
