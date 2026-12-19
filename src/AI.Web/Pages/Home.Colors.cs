namespace AI.Web.Pages;

using System.Net.Http;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Web.Components;

/// <summary>
/// The colours a person gives projects, chats and branches. A colour is one of the accent swatches
/// and is only drawn, never decided on, so each change is a single request and a patch of the list
/// the row came from instead of a reload of the whole sidebar.
/// </summary>
public partial class Home
{
    /// <summary>
    /// The CSS value of a stored swatch, for the row's own <c>--row-color</c> property, or null when
    /// the row has no colour or its colour is not one of the swatches. Nothing else reaches a style.
    /// </summary>
    private static string? SwatchColor(string? color) =>
        color is not null && SwatchPicker.Swatches.Contains(color, StringComparer.Ordinal)
            ? $"var(--accent-swatch-{color})"
            : null;

    /// <summary>
    /// The row's colour as the inline style that carries it, or null when it has none: the rules in
    /// app.css key on the presence of the property, so a row without a colour must not write an empty
    /// one — it would match those rules and paint nothing at all.
    /// </summary>
    private static string? SwatchStyle(string? color) =>
        SwatchColor(color) is { } swatch ? $"--row-color: {swatch}" : null;

    /// <summary>The colour of an alternative branch of the open chat; a branch never takes the chat's.</summary>
    private string? GetBranchColor(Guid branchId) =>
        _selectedChat?.Branches?.FirstOrDefault(branch => branch.Id == branchId)?.Color;

    /// <summary>
    /// Paints a project, or takes its colour off. The list keeps the row it already had — a colour
    /// changes how the row is drawn, not where it belongs — so its place among the pins and the
    /// order is left alone.
    /// </summary>
    private async Task SetProjectColorAsync(ProjectSummary project, string? color)
    {
        CloseContextMenus();
        try
        {
            var result = await ProjectApi.UpdateColorAsync(project.Id,
                new UpdateProjectColorRequest(color, project.Revision), CancellationToken.None);
            if (result.Project is not { } updated)
            {
                Notifications.ShowError(result.Status == ProjectUpdateStatus.NotFound
                    ? "This project no longer exists."
                    : "The project colour was not saved. Try again.");
                return;
            }

            ReplaceProject(project.Id, current => current with
            {
                Color = updated.Color, Revision = updated.Revision, UpdatedAt = updated.UpdatedAt
            });
            _sidebarAnnouncement = DescribeColorChange("project", project.Name, updated.Color);
        }
        catch (HttpRequestException)
        {
            Notifications.ShowError("The project colour was not saved. Try again.");
        }
    }

    /// <summary>Paints a chat, whichever list the row belongs to: its project's or Recents.</summary>
    private async Task SetChatColorAsync(ChatSummary chat, string? color)
    {
        CloseContextMenus();
        try
        {
            var updated = await ChatHistoryApi.UpdateColorAsync(chat.ProjectId, chat.Id,
                new UpdateChatColorRequest(color, chat.Revision), CancellationToken.None);
            if (updated is null)
            {
                Notifications.ShowError("The chat colour was not saved. Reload the chat list and try again.");
                return;
            }

            if (_selectedChat?.Id == updated.Id) _selectedChat = updated;
            await LoadChatsAsync(chat.ProjectId, refreshSelected: false);
            await RefreshRecentChatsAsync();
            _sidebarAnnouncement = DescribeColorChange("chat", chat.Title,
                _chats.FirstOrDefault(item => item.Id == updated.Id)?.Color);
        }
        catch (HttpRequestException)
        {
            Notifications.ShowError("The chat colour was not saved. Try again.");
        }
    }

    /// <summary>Paints one alternative branch of the open chat, which keeps a colour of its own.</summary>
    private async Task SetBranchColorAsync(BranchTreeItem branch, string? color)
    {
        if (_selectedProject is null || _selectedChat is null) return;
        CloseContextMenus();
        try
        {
            var updated = await ChatHistoryApi.UpdateBranchColorAsync(_selectedProject.Id, _selectedChat.Id,
                branch.RootId, new UpdateChatBranchColorRequest(color, _selectedChat.Revision), CancellationToken.None);
            if (updated is null)
            {
                Notifications.ShowError("The branch colour was not saved. Reload the chat and try again.");
                return;
            }

            _selectedChat = updated;
            _sidebarAnnouncement = DescribeColorChange("branch", branch.Title, GetBranchColor(branch.RootId));
        }
        catch (HttpRequestException)
        {
            Notifications.ShowError("The branch colour was not saved. Try again.");
        }
    }

    /// <summary>Applies a change to the project row with this id, in the list the sidebar draws.</summary>
    private void ReplaceProject(Guid projectId, Func<ProjectSummary, ProjectSummary> change)
    {
        var index = _projects.FindIndex(project => project.Id == projectId);
        if (index < 0) return;
        _projects[index] = change(_projects[index]);
        if (_selectedProject?.Id == projectId) _selectedProject = _projects[index];
    }

    private static string DescribeColorChange(string kind, string name, string? color) =>
        color is null ? $"Took the colour off the {kind} {name}." : $"Painted the {kind} {name} {color}.";
}
