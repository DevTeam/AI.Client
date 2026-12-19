// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable InconsistentNaming

// ReSharper disable UnusedMember.Local
namespace AI.Web;

using Chats;
using Composer;
using FileSystem;
using Git;
using AI.Contracts.Workspace;
using Layout;
using Markdown;
using Projects;
using Runs;
using Resources;
using Memory;
using Skills;
using Settings;
using State;
using Notifications;
using AI.Web.Components;
using Microsoft.AspNetCore.Components;
using AI.Contracts.Tools;
using AI.Contracts.Settings;
using Pure.DI;
using Navigation;
using Usage;
using Widgets;
using Updates;
using Pure.DI.MS;
using System.Diagnostics;
using Microsoft.JSInterop;

internal sealed partial class Composition : ServiceProviderFactory<Composition>
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Contracts.Composition")
            .DependsOn("AI.TextCorrection.Configuration.TextCorrectionComposition")
            .Hint(Hint.Comments, "Off")
            .Hint(Hint.ThreadSafe, "Off")
            .Root<ITextCorrectionLanguages>()
            .Root<TextCorrection.ITextAutoCorrectionAnalyzer>()
            .Root<TextCorrection.IWordBoundaries>()
            .Root<TextCorrection.ITextCorrectionPreparation>()
            .Root<HttpClient>()
            .Root<IApiBaseUrl>()
            .Root<IClientMode>()
            .Root<IHostConnection>()
            .Root<IClientMetadata>()
            .Root<IProjectApi>()
            .Root<IGitApi>()
            .Root<IGitPickerState>()
            .Root<IChatHistoryApi>()
            .Root<ISenderLocations>()
            .Root<IChatMessageDeltaMerger>()
            .Root<IMarkdownRenderer>()
            .Root<IWorkspaceLayoutService>()
            .Root<IWorkspaceStateService>()
            .Root<IGlobalSettingsApi>()
            .Root<IClientSettingsService>()
            .Root<IUpdateClient>()
            .Root<IPublishedDownloadLinks>()
            .Root<IThemeService>()
            .Root<IThemeChatRequests>()
            .Root<INotificationService>()
            .Root<IChatRunsApi>()
            .Root<IResourceApi>()
            .Root<IFilePreviewApi>()
            .Root<IFilePreviewViewers>()
            .Root<IFileMarkdownRenderer>()
            .Root<IReviewApi>()
            .Root<IWorkspaceUndoApi>()
            .Root<IWorkspaceUndoState>()
            .Root<IMemoryApi>()
            .Root<ISkillApi>()
            .Root<IRunStateService>()
            .Root<IChatComposerService>()
            .Root<IToolPresentations>()
            .Root<IToolResultCodec>()
            .Root<IConnectionContextLimitsResolver>()
            .Root<IToolDefaultDecision>()
            .Root<IUnifiedDiffParser>()
            .Root<IDropAccessPlanner>()
            .Root<IChatFeedProjection>()
            .Root<ITurnLiveText>()
            .Root<IDirectoryPickerState>()
            .Root<ISettingsTransferCodec>()
            .Root<ISettingsImportPlanner>()
            .Root<ISkillTransferCodec>()
            .Root<ISkillImportPlanner>()
            .Root<IRunStatusPresentation>()
            .Root<IComposerHistoryNavigator>()
            .Root<IReplySuggestionState>()
            .Root<INavigationCues>()
            .Root<IAppNavigationLinks>()
            .Root<IAppGuideApi>()
            .Root<IAppControlHints>()
            .Root<AI.Contracts.Navigation.IAppNavigationTargets>()
            .Root<AI.Contracts.Navigation.IAppGuideTopics>()
            .Root<IChatTipsState>()
            .Root<ISkillCommandMatcher>()
            .Root<ISettingsListFilter>()
            .Root<IResourceMentionMatcher>()
            .Root<ISearchResultPresentation>()
            .Root<IMentionLinkWriter>()
            .Root<IResourcePresenter>()
            .Root<IComposerContextPresentation>()
            .Root<IUsagePresentation>()
            .Root<IChatWidgetCatalog>()
            .Root<IChatWidgetLayout>()
            .Root<IChatFileStatisticsCalculator>()
            .Root<IChatToolStatisticsCalculator>()
            .Root<IChatSkillStatisticsCalculator>()
            .Root<IChatMemoryStatisticsCalculator>()
            .Root<IChatPerformanceCalculator>()
            .Root<IChatKnowledgeStatisticsCalculator>()
            .Root<IChatSubtaskStatisticsCalculator>()
            .Root<IChatTimelineStatisticsCalculator>()
            .Root<IChatBranchesStatisticsCalculator>()
            .Root<IChatReferenceStatisticsCalculator>()
            .Root<IChatModelStatisticsCalculator>()
            .Root<IChatTeamStatisticsCalculator>()
            .Root<AI.Contracts.Chats.IChatTeamRosterCalculator>()
            .Root<IChatUnfinishedStatisticsCalculator>()
            .Root<IChatPlanStatisticsCalculator>()
            .Root<IChatPlanClock>()
            .Root<IChatSchedulePresentation>()
            .Root<IChatScheduleApi>()
            .Root<AI.Contracts.Schedules.IScheduleCalendar>()
            .Root<AI.Contracts.Schedules.IScheduleDescriptions>()
            .Root<AI.Contracts.Runs.IUserPromptInputs>()
            .Root<IChatUsageStore>()
            .Root<IChatHistoryStatisticsCalculator>()
            .Root<IChatInstructionStatisticsCalculator>()
            .Root<IChatQuestionStatisticsCalculator>()
            .Root<IChatReviewStatisticsCalculator>()
            .Root<IHistoryCheckpointApi>()
            .Root<IDelayedBusyIndicatorFactory>()
            .Arg<string>("apiBaseUrl")
            .Arg<bool>("publicWeb")
            .Singleton<TextCorrectionLanguages, UpdateClient, ChatTipsState, ChatUsageStore,
                DesktopBadgeNotificationService, HostConnection, SafeMarkdownRenderer, WorkspaceLayoutService,
                WorkspaceUndoState, SenderLocations,
                WorkspaceStateService, RunStateService, ClientSettingsService, ThemeService,
                // Remembers the theme a chat is previewing between its requests.
                ThemeChatRequests,
                // Remembers the waits it saw since the open plan last changed.
                ChatPlanClock>()
            .Transient<GitPickerState, DropAccessPlanner, ChatFeed, TurnLiveText, DirectoryPickerState,
                SettingsTransferCodec, SettingsImportPlanner, RunStatusPresentation, ComposerHistoryNavigator,
                ReplySuggestionState, NavigationCues, AppNavigationLinks, AppGuideApi, AppControlHints,
                AI.Contracts.Navigation.AppNavigationTargets, AI.Contracts.Navigation.AppGuideTopics,
                SkillCommandMatcher, SettingsListFilter, ResourceMentionMatcher, SearchResultPresentation, MentionLinkWriter,
                ResourcePresenter, DiffSnapshotReader, ComposerContextPresentation, UsagePresentation,
                ChatWidgetCatalog, ChatWidgetLayout, ChatFileStatisticsCalculator, ChatToolStatisticsCalculator,
                ChatPerformanceCalculator, ChatKnowledgeStatisticsCalculator, ChatSubtaskStatisticsCalculator,
                ChatTimelineStatisticsCalculator, ChatBranchesStatisticsCalculator, ChatReferenceStatisticsCalculator,
                ChatModelStatisticsCalculator, ChatTeamStatisticsCalculator, ChatUnfinishedStatisticsCalculator,
                ChatSchedulePresentation, ChatScheduleApi,
                ChatUsageApi, HistoryCheckpointApi, PublishedDownloadLinks,
                SystemBusyIndicatorTime, DelayedBusyIndicatorFactory, ApiBaseUrl, ClientMode, ClientMetadata, ChatComposerService,
                ChatMessageDeltaMerger, ProjectApi, ChatHistoryApi, GlobalSettingsApi, ChatRunsApi, FileSystemApi,
                GitApi, ResourceApi, ReviewApi, WorkspaceUndoApi, MemoryApi, SkillApi, FilePreviewApi, FilePreviewViewers,
                FileMarkdownRenderer>()
            .Transient<MediaFilePreviewRegistration, TextFilePreviewRegistration,
                DirectoryFilePreviewRegistration, ArchiveFilePreviewRegistration>(Tag.Unique)
            .Transient<NotificationService>("base")
            .Transient<SkillTransferCodec, SkillImportPlanner>()
            .Transient<DesktopUnreadCountPublisher, ChatSkillStatisticsCalculator, ChatPlanStatisticsCalculator,
                ChatMemoryStatisticsCalculator, ChatHistoryStatisticsCalculator, ChatInstructionStatisticsCalculator,
                ChatQuestionStatisticsCalculator, ChatReviewStatisticsCalculator>()
            .Bind<TimeProvider>().To(_ => TimeProvider.System)
            .Transient((IApiBaseUrl arg, IClientMode mode, IJSRuntime jsRuntime) =>
                new HttpClient(new BridgeAuthorizationHandler(mode, jsRuntime)
                {
                    InnerHandler = new HttpClientHandler()
                }) { BaseAddress = arg.Value });
}
