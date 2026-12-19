namespace AI.Web.Pages;

using System.Net.Http;
using AI.Contracts.Chats;
using AI.Contracts.Schedules;
using Microsoft.AspNetCore.Components.Web;

/// <summary>
/// The sidebar's Upcoming section: the scheduled chats that come due within the next day, across every
/// project, the soonest first, and under them the chats whose schedule has finished its work, the
/// run that ended last first. A row says how long is left before its run starts; a chat that has
/// finished keeps its row, without a countdown, pushed down by the newer ones until it falls past
/// the window the section remembers. The section folds and pages like Recents, and it is absent
/// while there is nothing to show. A row opens its chat in its project, which keeps its fold, and
/// lists the chat's branches under itself.
/// </summary>
public partial class Home
{
    // How many rows one step adds is a setting; "Show more" adds one step at a time, "Show less"
    // takes one back, as Recents does.
    private int _soonChatCount = Settings.ClientSettings.DefaultSoonChatCount;
    private int SoonChatsShown => Math.Clamp(_soonChatCount,
        Settings.ClientSettings.MinSoonChatCount, Settings.ClientSettings.MaxSoonChatCount);
    // The steps taken past the setting, which is what the browser remembers.
    private int _soonChatPages;
    /// <summary>
    /// How many rows Upcoming lists right now: the setting, and one more step per "Show more" taken.
    /// Nothing caps it, so the chats that finished long ago stay reachable.
    /// </summary>
    private int SoonChatsVisible => SoonChatsShown * (1 + _soonChatPages);
    /// <summary>
    /// How many the Host is asked for: what is listed and one step beyond it, so the pager knows how
    /// many the next "Show more" would add.
    /// </summary>
    private int SoonChatsFetch => SoonChatsShown == 0 ? 0 : SoonChatsVisible + SoonChatsShown;

    private readonly List<ScheduledChatSummary> _soonChats = [];
    private int _soonChatsRequest;
    private bool _soonFolded;

    /// <summary>The scheduled chats read from the Host, soonest first and finished last.</summary>
    private List<ScheduledChatSummary> GetSoonChats() => _soonChats;

    /// <summary>
    /// The chats the section shows at this moment: the number set in Settings and one more step per
    /// "Show more" taken, and none while the section is folded.
    /// </summary>
    private List<ScheduledChatSummary> GetVisibleSoonChats() => _soonFolded
        ? []
        : GetSoonChats().Take(SoonChatsVisible).ToList();

    /// <summary>Whether another step of "Show more" would put a chat on screen.</summary>
    private bool CanShowMoreSoonChats() => GetSoonChats().Count > SoonChatsVisible;

    /// <summary>
    /// How many the next "Show more" adds: one step, or what is left of the list when that is less.
    /// The Host is asked for one step beyond the list on screen, so the count here is exact.
    /// </summary>
    private int GetNextSoonChatStep() => Math.Min(SoonChatsShown, GetSoonChats().Count - SoonChatsVisible);

    /// <summary>Whether "Show less" would take a step back, without going under the setting.</summary>
    private bool CanShowFewerSoonChats => _soonChatPages > 0;

    /// <summary>
    /// "now", "~33s", "~5m", "~3h": how long is left before the chat's run starts, and nothing for
    /// a chat whose schedule has finished its work — a finished row has no countdown to run down.
    /// </summary>
    private static string? GetSoonLead(DateTimeOffset? dueAt, DateTimeOffset now)
    {
        if (dueAt is not { } due) return null;
        var left = due - now;
        if (left <= TimeSpan.Zero) return "now";
        if (left < TimeSpan.FromMinutes(1)) return $"~{Math.Ceiling(left.TotalSeconds):0}s";
        if (left < TimeSpan.FromHours(1)) return $"~{left.Minutes}m";
        if (left < TimeSpan.FromDays(1)) return $"~{(int)left.TotalHours}h";
        return $"~{(int)left.TotalDays}d";
    }

    /// <summary>Reads the scheduled chats the section lists; the Host's own countdown is not needed.</summary>
    private async Task RefreshSoonChatsAsync()
    {
        var request = ++_soonChatsRequest;
        IReadOnlyList<ScheduledChatSummary> soon;
        try { soon = await ScheduleApi.ListSoonAsync(SoonChatsFetch, CancellationToken.None); }
        // Unreachable Host: the event stream reports the outage itself, and the list it had stays.
        catch (HttpRequestException) { return; }
        // A slower, older answer must not replace a newer one.
        if (request != _soonChatsRequest) return;
        _soonChats.Clear();
        _soonChats.AddRange(soon);
    }

    private void RefreshSoonChatsInBackground() => _ = InvokeAsync(async () =>
    {
        await RefreshSoonChatsAsync();
        StateHasChanged();
    });

    // A scheduled chat opens in its project, which keeps its fold, and lists its branches under the
    // row it was opened from, as a Recents row does.
    private Task OpenSoonChatRowAsync(ChatSummary chat)
    {
        _branchHost = (ChatListSurface.Soon, chat.Id, null);
        return OpenChatFromListAsync(chat);
    }

    private async Task OpenSoonScheduleAsync(ScheduledChatSummary soon)
    {
        _branchHost = (ChatListSurface.Soon, soon.Chat.Id, soon.BranchId);
        await OpenChatFromListAsync(soon.Chat);
        if (soon.BranchId is { } branchId && branchId != soon.Chat.Id)
            await NavigateToTargetAsync(new WorkspaceTarget(soon.Chat.ProjectId, soon.Chat.Id, branchId, null, false));
    }

    private void SetSoonChatCount(int count)
    {
        _soonChatCount = count;
        // A new step starts from the setting again: the pages taken were counted in the old one.
        _soonChatPages = 0;
        RefreshSoonChatsInBackground();
    }

    private Task ToggleSoonFoldedAsync()
    {
        _soonFolded = !_soonFolded;
        return SaveRecentsStateAsync();
    }

    /// <summary>
    /// One step more of the list, as Recents pages: the Host is asked again for the step it adds.
    /// </summary>
    private Task ShowMoreSoonChatsAsync()
    {
        _soonChatPages++;
        RefreshSoonChatsInBackground();
        return SaveRecentsStateAsync();
    }

    private Task ShowFewerSoonChatsAsync()
    {
        _soonChatPages = PagesBack(_soonChatPages);
        return SaveRecentsStateAsync();
    }

    /// <summary>
    /// Escape on the Upcoming heading folds the section and hands the keyboard back to the open
    /// project, so the tree is where the person was rather than nowhere.
    /// </summary>
    private async Task OnScheduledToggleKeyDown(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs args)
    {
        if (args.Key != "Escape" || _soonFolded) return;
        await ToggleSoonFoldedAsync();
        await WorkspaceLayoutService.FocusAdjacentItemAsync(".project-nav-row", ".project-link", "Home");
    }
}
