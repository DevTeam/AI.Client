namespace AI.Web.Pages;

using Microsoft.JSInterop;

public partial class Home
{
    private string? _linkedSkillId;
    private string? _linkedSkillSource;
    private string? _linkedToolName;
    private int _linkedSelection;

    private Task OpenAppNavigationLinkAsync(string href) => OpenAppNavigationLinkAsync(href, focus: false);

    private async Task OpenAppNavigationLinkAsync(string href, bool focus)
    {
        var target = NavigationLinks.Parse(href, _selectedProject?.Id);
        if (target is null)
        {
            Notifications.ShowError("This application navigation link is invalid or unsupported.");
            return;
        }
        try
        {
            if (target.SkillId is { } skillId)
            {
                if (target.ProjectId != Guid.Empty && _projects.All(project => project.Id != target.ProjectId))
                {
                    Notifications.ShowError("The project in this link is unavailable.");
                    return;
                }
                var skill = await SkillApi.ResolveAsync(skillId, target.ProjectId == Guid.Empty ? null : target.ProjectId,
                    CancellationToken.None);
                if (skill is null) { Notifications.ShowError("The skill in this link is unavailable."); return; }
                var projectSkill = skill.Source is "Project" or "Workspace";
                if (projectSkill && target.ProjectId != _selectedProject?.Id)
                    await NavigateToTargetAsync(new WorkspaceTarget(target.ProjectId, null, null, null, false));
                var section = projectSkill ? "ProjectSkills" : "Skills";
                if (_globalSection != section) await OpenGlobalSection(section);
                if (_globalSection != section) return;
                _linkedSkillId = skill.Id;
                _linkedSkillSource = skill.Source;
                _linkedSelection++;
            }
            else if (target.ToolName is { } toolName)
            {
                if (_globalSection != "MCP") await OpenGlobalSection("MCP");
                if (_globalSection != "MCP") return;
                _linkedToolName = toolName;
                _linkedSelection++;
            }
            else if (target.Target is "project" or "chat" or "branch")
            {
                await NavigateToTargetAsync(new WorkspaceTarget(target.ProjectId, target.ChatId, target.BranchId, null, false));
                await SyncWorkspaceUrlAsync();
            }
            else
            {
                if (target.ProjectId != Guid.Empty && _projects.All(project => project.Id != target.ProjectId))
                {
                    Notifications.ShowError("The project in this link is unavailable.");
                    return;
                }
                if (target.ChatId is { } chatId)
                {
                    var chat = await ChatHistoryApi.GetAsync(target.ProjectId, chatId, CancellationToken.None);
                    if (chat is null || !chat.AllowChatNavigation) { Notifications.ShowError("The chat in this link is unavailable."); return; }
                }
                await RevealGuideTargetAsync(target);
                await InvokeAsync(StateHasChanged);
                var module = _guideModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./js/appGuide.js");
                if (!await module.InvokeAsync<bool>("revealNavigationTarget", target, focus))
                    Notifications.ShowError("The control in this link is unavailable in the current view.");
            }
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or JSException)
        {
            Notifications.ShowError("The destination in this link could not be opened.");
        }
        await InvokeAsync(StateHasChanged);
    }
}
