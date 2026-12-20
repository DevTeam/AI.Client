namespace AI.Web.Widgets;

using AI.Contracts.Navigation;
using AI.Contracts.Resources;

/// <summary>How one widget sits in the chat's widget column, as the person left it.</summary>
public sealed record ChatWidgetPreference(string Id, bool Hidden = false, bool Collapsed = false);

/// <summary>Which turns a widget's figures cover.</summary>
public enum ChatWidgetScope
{
    Chat,
    LastTurn,
}

/// <summary>A kind of widget the column can hold.</summary>
/// <param name="Description">One line for the list where widgets are shown and hidden.</param>
public sealed record ChatWidgetDefinition(string Id, string Title, string Icon, string Description, char ShortcutKey);

public interface IChatWidgetCatalog
{
    /// <summary>Every widget this build has, in the order a new column shows them.</summary>
    IReadOnlyList<ChatWidgetDefinition> Widgets { get; }

    ChatWidgetDefinition? Find(string id);
}

public sealed class ChatWidgetCatalog(IAppNavigationTargets targets) : IChatWidgetCatalog
{
    public const string ChatContext = "chat-context";
    public const string ChatUsage = "chat-usage";
    public const string ChatHistory = "chat-history";
    public const string ChatInstructions = "chat-instructions";
    public const string ChatQuestions = "chat-questions";
    public const string ChatReviews = "chat-reviews";
    public const string ChatFiles = "chat-files";
    public const string ChatTools = "chat-tools";
    public const string ChatSkills = "chat-skills";
    public const string ChatMemory = "chat-memory";
    public const string ChatPerformance = "chat-performance";
    public const string ChatSubtasks = "chat-subtasks";
    public const string ChatKnowledge = "chat-knowledge";
    public const string ChatTimeline = "chat-timeline";
    public const string ChatBranches = "chat-branches";
    public const string ChatReferences = "chat-references";
    public const string ChatModels = "chat-models";
    public const string ChatTeam = "chat-team";
    public const string ChatUnfinished = "chat-unfinished";
    public const string ChatSchedule = "chat-schedule";
    public const string ChatPlan = "chat-plan";
    public const string AppGuide = "app-guide";

    public IReadOnlyList<ChatWidgetDefinition> Widgets { get; } =
    [
        new(ChatSchedule, "Schedule", "stopwatch", targets.Find("widgets." + ChatSchedule)!.Hint!, 'S'),
        new(ChatPlan, "Plan", "list-checks", targets.Find("widgets." + ChatPlan)!.Hint!, 'P'),
        new(ChatContext, "Context", "chart-pie", targets.Find("widgets." + ChatContext)!.Hint!, 'C'),
        new(ChatUsage, "Usage", "gauge", targets.Find("widgets." + ChatUsage)!.Hint!, 'U'),
        new(ChatHistory, "History", "scroll", targets.Find("widgets." + ChatHistory)!.Hint!, 'H'),
        new(ChatInstructions, "Instructions", "file-text", targets.Find("widgets." + ChatInstructions)!.Hint!, 'I'),
        new(ChatQuestions, "Questions", "message-circle", targets.Find("widgets." + ChatQuestions)!.Hint!, 'Q'),
        new(ChatReviews, "Reviews", "clipboard", targets.Find("widgets." + ChatReviews)!.Hint!, 'R'),
        new(ChatFiles, "Files", "diff", targets.Find("widgets." + ChatFiles)!.Hint!, 'F'),
        new(ChatTools, "Tools", "tool", targets.Find("widgets." + ChatTools)!.Hint!, 'T'),
        new(ChatSkills, "Skills", "skill", targets.Find("widgets." + ChatSkills)!.Hint!, 'K'),
        new(ChatMemory, "Memory", "memory", targets.Find("widgets." + ChatMemory)!.Hint!, 'M'),
        new(ChatPerformance, "Performance", "timer", targets.Find("widgets." + ChatPerformance)!.Hint!, 'E'),
        new(ChatSubtasks, "Subtasks", "fork", targets.Find("widgets." + ChatSubtasks)!.Hint!, 'A'),
        new(ChatKnowledge, "Knowledge", "book", targets.Find("widgets." + ChatKnowledge)!.Hint!, 'W'),
        new(ChatReferences, "References", "link", targets.Find("widgets." + ChatReferences)!.Hint!, 'L'),
        new(ChatModels, "Models", "cpu", targets.Find("widgets." + ChatModels)!.Hint!, 'O'),
        new(ChatTimeline, "Timeline", "history", targets.Find("widgets." + ChatTimeline)!.Hint!, 'D'),
        new(ChatBranches, "Branches", "git-branch", targets.Find("widgets." + ChatBranches)!.Hint!, 'B'),
        new(ChatTeam, "Team", "users", targets.Find("widgets." + ChatTeam)!.Hint!, 'G'),
        new(ChatUnfinished, "Unfinished work", "list-checks", targets.Find("widgets." + ChatUnfinished)!.Hint!, 'X'),
        new(AppGuide, "Application guide", "book", targets.Find("widgets." + AppGuide)!.Hint!, 'Y')
    ];

    public ChatWidgetDefinition? Find(string id) => Widgets.FirstOrDefault(widget => widget.Id == id);
}

/// <summary>
/// Keeps the saved order of widgets in step with the widgets that exist. Saved preferences outlive
/// builds: a widget added later joins at the end, one that no longer exists is dropped, and the
/// person's order of the rest is kept.
/// </summary>
public interface IChatWidgetLayout
{
    IReadOnlyList<ChatWidgetPreference> Arrange(IReadOnlyList<ChatWidgetPreference>? saved);

    /// <summary>Puts <paramref name="id"/> right before <paramref name="beforeId"/>, or last when that is null.</summary>
    IReadOnlyList<ChatWidgetPreference> Move(IReadOnlyList<ChatWidgetPreference> widgets, string id, string? beforeId);

    /// <summary>Moves <paramref name="id"/> by <paramref name="offset"/> places among the visible widgets.</summary>
    IReadOnlyList<ChatWidgetPreference> MoveBy(IReadOnlyList<ChatWidgetPreference> widgets, string id, int offset);

    IReadOnlyList<ChatWidgetPreference> Update(IReadOnlyList<ChatWidgetPreference> widgets, string id,
        Func<ChatWidgetPreference, ChatWidgetPreference> change);

    /// <summary>
    /// Sets <see cref="ChatWidgetPreference.Collapsed"/> on every *visible* widget. Hidden widgets
    /// keep their saved state — the person is not looking at them, so changing what they would see
    /// when next shown would be surprising. Order and <see cref="ChatWidgetPreference.Hidden"/>
    /// are preserved.
    /// </summary>
    IReadOnlyList<ChatWidgetPreference> SetCollapsed(IReadOnlyList<ChatWidgetPreference> widgets, bool collapsed);
}

public sealed class ChatWidgetLayout(IChatWidgetCatalog catalog) : IChatWidgetLayout
{
    public IReadOnlyList<ChatWidgetPreference> Arrange(IReadOnlyList<ChatWidgetPreference>? saved)
    {
        var known = (saved ?? [])
            .Where(item => catalog.Find(item.Id) is not null)
            .DistinctBy(item => item.Id)
            .ToList();
        known.AddRange(catalog.Widgets.Where(widget => known.All(item => item.Id != widget.Id))
            .Select(widget => new ChatWidgetPreference(widget.Id)));
        return known;
    }

    public IReadOnlyList<ChatWidgetPreference> Move(IReadOnlyList<ChatWidgetPreference> widgets, string id, string? beforeId)
    {
        if (id == beforeId || widgets.FirstOrDefault(item => item.Id == id) is not { } moved) return widgets;
        var rest = widgets.Where(item => item.Id != id).ToList();
        var index = beforeId is null ? -1 : rest.FindIndex(item => item.Id == beforeId);
        rest.Insert(index < 0 ? rest.Count : index, moved);
        return rest;
    }

    public IReadOnlyList<ChatWidgetPreference> MoveBy(IReadOnlyList<ChatWidgetPreference> widgets, string id, int offset)
    {
        // Hidden widgets keep their places but are not stepped over one by one: the person moves
        // among what they can see.
        var visible = widgets.Where(item => !item.Hidden).ToList();
        var index = visible.FindIndex(item => item.Id == id);
        if (index < 0 || offset == 0) return widgets;
        var target = Math.Clamp(index + offset, 0, visible.Count - 1);
        if (target == index) return widgets;
        var beforeId = offset > 0
            ? target + 1 < visible.Count ? visible[target + 1].Id : null
            : visible[target].Id;
        return Move(widgets, id, beforeId);
    }

    public IReadOnlyList<ChatWidgetPreference> Update(IReadOnlyList<ChatWidgetPreference> widgets, string id,
        Func<ChatWidgetPreference, ChatWidgetPreference> change) =>
        widgets.Select(item => item.Id == id ? change(item) with { Id = id } : item).ToArray();

    public IReadOnlyList<ChatWidgetPreference> SetCollapsed(IReadOnlyList<ChatWidgetPreference> widgets, bool collapsed) =>
        widgets.Select(item => item.Hidden || item.Collapsed == collapsed
            ? item
            : item with { Collapsed = collapsed }).ToArray();
}

/// <summary>
/// What a widget gets from the column it sits in: which one it is, how it is shown, and the
/// actions every widget header offers. A widget draws its own content inside the shared shell.
/// </summary>
public sealed record ChatWidgetContext(
    ChatWidgetDefinition Definition,
    ChatWidgetPreference Preference,
    Func<Task> ToggleCollapsed,
    Func<Task> Hide,
    Func<int, Task> Move,
    bool GuideExpanded = false,
    ChatWidgetActions? Actions = null)
{
    /// <summary>The page's actions for a widget row; none outside the page, as in tests.</summary>
    public ChatWidgetActions Act => Actions ?? ChatWidgetActions.None;
}

/// <summary>
/// The two things a widget row can do, the same way in every widget (docs/29-chat-widgets.md, Rows):
/// open what the row is about where it lives, and show where the chat used it. Widgets never open
/// drawers or scroll the transcript themselves; the page does, through these.
/// </summary>
/// <param name="ShowMessage">Scrolls the transcript to a message and marks it for a moment.</param>
/// <param name="OpenResource">Opens a file, directory, upload, review, chat, project or skill.</param>
/// <param name="Navigate">Follows an application link (<c>aiclient://navigate/...</c>).</param>
public sealed record ChatWidgetActions(
    Func<Guid, Task> ShowMessage,
    Func<ChatResource, Task> OpenResource,
    Func<string, Task> Navigate)
{
    public static ChatWidgetActions None { get; } =
        new(_ => Task.CompletedTask, _ => Task.CompletedTask, _ => Task.CompletedTask);

    /// <summary>Whether <see cref="OpenResource"/> has somewhere to take <paramref name="resource"/>.</summary>
    public static bool CanOpen(ChatResource resource) => resource.Kind switch
    {
        ChatResourceKind.Diff => false,
        ChatResourceKind.Chat or ChatResourceKind.Project => Guid.TryParse(resource.Path, out _),
        _ => resource.Path.Length > 0 || resource.AssetId is not null
    };

    /// <summary>
    /// Where a chat reference opens when it is not simply a chat of this project: the branch it
    /// names, or the main branch of a chat in another project. Null for a whole chat of this project.
    /// </summary>
    public static string? ChatLink(ChatResource resource, Guid projectId) =>
        resource is { Kind: ChatResourceKind.Chat } && (resource.ProjectId is not null || resource.BranchId is not null)
        && Guid.TryParse(resource.Path, out var chatId)
            ? $"aiclient://navigate/branch?projectId={resource.ProjectId ?? projectId}&chatId={chatId}&branchId={resource.BranchId ?? chatId}"
            : null;

    /// <summary>The settings page of a skill.</summary>
    public static string SkillLink(string skillId) =>
        $"aiclient://navigate/settings.skills?skillId={Uri.EscapeDataString(skillId)}";

    /// <summary>The settings page of a tool, by the name it is called with.</summary>
    public static string ToolLink(string callName) =>
        $"aiclient://navigate/settings.tools?toolName={Uri.EscapeDataString(callName)}";

    public const string ConnectionsLink = "aiclient://navigate/settings.connections";
}
