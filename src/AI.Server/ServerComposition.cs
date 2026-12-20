// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Server;

using System.Diagnostics;
using Application.Chat;
using Application.Chats;
using Application.Instructions;
using Application.Memory;
using Application.Notifications;
using Application.Projects;
using Application.Resources;
using Application.Runs;
using Application.Schedules;
using Application.Search;
using Application.Settings;
using Application.Skills;
using Application.Tools;
using Application.Tools.Commands;
using Application.Usage;
using Application.Users;
using Application.Workspace;
using AI.Updates;
using Hosting;
using Pure.DI;
using Pure.DI.MS;

/// <summary>The standard server graph and its ASP.NET service-provider bridge.</summary>
internal sealed partial class ServerComposition : ServiceProviderFactory<ServerComposition>
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Server.Composition")
            .Hint(Hint.Comments, "Off")
            .Transient<AiClientServer>()
            .Root<IAiClientServer>(nameof(Server))
            .Root<IHostDescriptor>()
            .Root<ILocalModelService>()
            .Root<IDirectoryBrowser>()
            .Root<IGitBrowser>()
            .Root<IProjectService>()
            .Root<AI.Application.IBrowserSessions>()
            .Root<IChatService>()
            .Root<IChatKindPolicyRegistry>()
            .Root<IChatArchiveService>()
            .Root<IChatScheduleService>()
            .Root<IScheduledChatQuery>()
            .Root<ISkillCatalog>()
            .Root<IWorkspaceSkillCatalog>()
            .Root<ISkillRunner>()
            .Root<IChatSearchService>()
            .Root<ITokenUsageService>()
            .Root<IHistoryCheckpointService>()
            .Root<IChatHistoryCompaction>()
            .Root<IGlobalSettingsService>()
            .Root<IBackgroundAssistant>()
            .Root<ICommandRuleService>()
            .Root<IConnectionImageProbe>()
            .Root<IChatEndpoint>()
            .Root<IChatRunDispatcher>()
            .Root<IGuideChats>()
            .Root<IChatReplySuggestions>()
            .Root<IResourceService>()
            .Root<IWorkspacePathResolver>()
            .Root<IChatTemporaryDirectory>()
            .Root<IWorkspaceFileSearch>()
            .Root<IReviewService>()
            .Root<IWorkspaceUndoService>()
            .Root<IWorkspaceUndoGuard>()
            .Root<IFilePreviewService>()
            .Root<IResourceAssetService>()
            .Root<IReviewCommentSuggestions>()
            .Root<IMemoryService>()
            .Root<IProjectInstructionsService>()
            .Root<IStandingInstructions>()
            .Root<IChatBranchIds>()
            .Root<IToolSessionFactory>()
            .Root<IExternalToolSessionFactory>()
            .Root<IAppNavigationSignal>()
            .Root<IRunEventsPublisher>()
            .Root<IBrowserAccessService>()
            .Root<IInstalledDesktop>()
            .Root<IUserDirectory>()
            .Root<IUserScope>()
            .Root<IHostUpdateService>();
}
