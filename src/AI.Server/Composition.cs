// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Server;

using System.Diagnostics;
using Application.Chat;
using Application.Chats;
using Application.Instructions;
using Application.Memory;
using Application.Notifications;
using Application.Plans;
using Application.Projects;
using Application.Runs;
using Application.Schedules;
using Application.Schemas;
using Application.Search;
using Application.Resources;
using Application.Settings;
using Application.Skills;
using Application.Tools;
using Application.Tools.Commands;
using Application.Workspace;
using Application.Usage;
using Application.Users;
using AI.FileSystem;
using AI.Contracts.Workspace;
using AI.Contracts.Navigation;
using Hosting;
using Hosting.Endpoints;
using Infrastructure.Chat;
using Infrastructure.Credentials;
using Infrastructure.Logging;
using Infrastructure.Projects;
using Infrastructure.Settings;
using Infrastructure.Storage;
using Infrastructure.Tools;
using Infrastructure.Workspace;
using Infrastructure.Usage;
using Microsoft.Extensions.Logging;
using Mcp.App;
using Pure.DI;
using AI.Updates;

/// <summary>
/// Shared bindings for the standard server and test graphs with replacement services.
/// </summary>
internal sealed class Composition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup(kind: CompositionKind.Internal)
            .DependsOn("AI.Contracts.Composition")
            .DependsOn("AI.Server.NativeFileSystemComposition")
            .Hint(Hint.Comments, "Off")
            // What the entry point decided before starting the server: its command line, parsed.
            .Arg<ServerOptions>("options")
            // Shared state that must keep its identity across requests: storage repositories with their
            // write gates, chat synchronization, change and navigation signals, the run dispatcher,
            // usage accounting, preview tickets, parsed caches, the pool of running MCP servers and the
            // running update service.
            // The ambient user context is one instance so that a scope entered by a request is the
            // one every service of that request reads.
            .Singleton<AmbientUserContext, FilePreviewService, ResourceAssetService, HostUpdateService, BrowserAccessService,
                JsonProjectRepository, JsonProjectOrderRepository, JsonProjectPinRepository, ChatSynchronization, ChatTransportActivity,
                JsonGlobalSettingsRepository, JsonResourceRepository, JsonReviewRepository, JsonMemoryRepository,
                JsonProjectInstructionsRepository, ChatRunDispatcher, BackgroundAssistant,
                ModelContentCheckpointService, ModelInstructionRegistry, ToolCatalogRegistry, ToolConcepts, WorkspaceChangeTracker, ChatPlans,
                WorkspaceUndoService, SubtaskRuns, ToolSetMemory,
                ContextEstimateSamples, AppDataChangeSignal, AppNavigationSignal, AppOperationLog, WorkspaceFileSearch,
                TokenUsageMeter, JsonLinesTokenUsageLedger, PromptPrefixTracker, UsageCostEstimator, ConnectionRateLimits,
                JsonHistoryCheckpointRepository, SkillCatalog, SkillRunner, ContextTextTokenizer, ChatScheduler, JsonCommandRuleRepository,
                ChatKindPolicyRegistry, ConnectionContextWindowDetector, JsonLineFileLoggerProvider, ChatReplySuggestions, ChatRepositoryRouter,
                AssistSessionPool, ExternalMcpServerPool, JsonMcpToolListCache, JsonSchemaCache>()
            .Bind<IPersistentChatRepository>().As(Lifetime.Singleton).To<JsonChatRepository>()
            .Bind<IHostLifetimeChatRepository>().As(Lifetime.Singleton).To<HostLifetimeChatRepository>()
            .Bind<IPersistentChatRunRepository>().As(Lifetime.Singleton).To<JsonChatRunRepository>()
            .Bind<IHostLifetimeChatRunRepository>().As(Lifetime.Singleton).To<HostLifetimeChatRunRepository>()
            .Bind<IChatRunRepository>().As(Lifetime.Singleton).To<ChatRunRepositoryRouter>()
            // Credentials: DPAPI on Windows; elsewhere AES-GCM under a key in the system keyring,
            // or in the data directory when the machine has no working keyring.
            .Singleton<IUserDataProtector>(ctx =>
            {

                if (OperatingSystem.IsWindows())
                {
                    ctx.Inject<ProtectedDataUserDataProtector>(out var windows);
                    return windows;
                }

                ctx.Inject<MasterKeyUserDataProtector>(out var portable);
                return portable;
            })
            .Singleton(_ => new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
            .Bind<ILocalModelService>().As(Lifetime.Singleton).To<LocalModelService>()
            .Transient<LocalModelPackageLocator, AppHostStatus>()
            .Transient(_ => new LocalModelOptions(Environment.GetEnvironmentVariable("AI_LOCAL_MODEL_DIRECTORY")
                ?? Path.Combine(AppContext.BaseDirectory, "local-ai"),
                Environment.GetEnvironmentVariable("AI_LOCAL_MODEL_DIRECTORY") is null
                && System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "AI.Desktop"
                    ? AppContext.BaseDirectory : null))
            // Workers and exclusive control leases belong to the Host.
            .Singleton<BrowserSessions>()
            .Transient<AgentBrowserEndpoints>(Tag.Unique)
            .Bind<IAppTool>(Tag.Unique).To<BrowserRequestControl>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserTabs>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserNavigate>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserInspect>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserAct>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserRead>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserWait>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserScreenshot>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserDiagnostics>()
            .Bind<IAppTool>(Tag.Unique).To<BrowserViewport>()
            // Reading embedded skill definitions once avoids repeated parsing.
            .Singleton<McpComponentCatalog, McpBundleStore>()
            .Transient<AI.Bundles.McpBundleReader>()
            .Singleton(_ => new AI.Bundles.BundleSource(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }))
            .Transient<McpComponentManifestReader, McpComponentValidator, ComponentSkillCatalog>()
            .Singleton<BuiltInSkillCatalog>("built-in")
            .Singleton<OpenAiCompatibleChatCompletionClient>("base")
            // Server hosting, storage and the chat services built on them.
            .Transient<CompositeToolSessionFactory, ChatArchiveService, UpdateManagerFactory, PublishedUpdateFeed, UpdateInstaller,
                UpdateInstallationProvider, ApiExceptionHandler, WebClientHost, HostDescriptor,
                ChatEndpoint, RunEventsPublisher, RunSnapshotComparer, InstalledDesktop, InstanceStorageLocation, UserStorageLocation,
                DataDirectoryLock, HostAddressFile, ProjectStoragePaths, ChatStoragePaths, ChatRunStoragePaths, GlobalSettingsPaths,
                PhysicalDirectoryBrowser, ProjectDocumentSerializer, Uuid7IdGenerator,
                SystemClock, ProjectService, ChatDocumentSerializer, ChatService, ChatSearchService, PinOrderKeys,
                ChatBranchSettingsResolver,
                ChatCompletionSseParser, ContextPlanDiagnostics, ChatTransportPolicy, ProtectedGlobalSecretStore,
                ResourceService, ResourceModelProjection, ProjectPathAccess, WorkspacePathResolver, ReviewService,
                ChatTemporaryDirectory, SystemShell,
                MemoryService, ProjectInstructionsService, FilePreviewFormats, FilePreviewTextReader,
                TextFilePreviewFormat, WorkspaceUndoGuard, ExecutableLocator, CommandParser, CommandRuleService, ToolRuleProfiles,
                WorkspaceInstructionFileReader, WorkspaceSkillCatalog, StandingInstructions, GlobalSettingsService,
                OpenAiCompatibleConnectionModelsResolver, ConnectionImageProbe, ChatContext, ModelMessageHeader, TeamStatusBrief,
                LocalUserDirectory, LocalUserResolver, UserScopeMiddleware>()
            // The adapters behind ADR-014's ports, in a call of their own for the same reason.
            .Transient<MessageTargetResolver, TeamCompletionPolicy>()
            .Transient<DirectoryBlobStore, JsonScheduleDocumentRepository, FileExtensionMediaTypes, PublishedHostFile, AssistantReviewAnswer>()
            // Tools, their policies and the skills and schedules that drive them. Kept as a second
            // call because the generator declares a limited number of type parameters per overload.
            .Transient<ChatAgent, ChatAgentInstructions, ParallelToolReads, ChatRunSnapshotProjector, ChatRunRecovery, ContextTokenEstimator,
                ChatContextCompactor, ChatContextPlanner, KeyringOrFileMasterKeyStore, ModelInstructionComposer,
                AdaptiveContextPolicy, ToolResultContextProjector, ToolDiscoveryGuidance, ToolCallStandIn,
                ToolPolicyResolver, LineDiff, MasterKeyFormat, ProcessCommandRunner, AppWrites, AppMcpServerHost,
                ExternalToolSessionFactory, ExternalMcpConnector, LocalToolEnvironment, ChatBranchIds, ToolUserInterface, GitWorkspaceDiffReader, GitBrowser,
                FileExcerptReader, ChatCompletionUsageReader, TokenUsageAggregator, TokenUsageService,
                RateLimitHeaderReader, ContextSummaryWriter, HistoryCheckpointService, ChatHistoryCompaction,
                ToolAutoApprover, GuideChats, ConnectionChoice, ReviewCommentSuggestions, AppToolReply,
                GenericSkillExecutor, SkillGuide, SkillRouting, SkillCandidateSelector, AppNavigationTargets, AppGuideTopics, AppGuideLanguageContext,
                ChatScheduleStore, ChatScheduleService, ScheduledChatPass, ScheduleDemo, ScheduledChatQuery>()
            .Transient<IKeyringMasterKeyStore>(ctx =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    ctx.Inject<KeychainMasterKeyStore>(out var keychain);
                    return keychain;
                }

                ctx.Inject<SecretServiceMasterKeyStore>(out var secretService);
                return secretService;
            })
            .Bind<IFileMasterKeyStore>().To<FileMasterKeyStore>()
            // Executors share a contract; tags identify the role without concrete dependencies.
            .Transient<ChatRenameSkill>("chat-rename")
            .Transient<ChatReplySuggestSkill>("chat-reply-suggest")
            .Transient<ChatCommentSuggestSkill>("chat-comment-suggest")
            .Transient<SkillRouteSkill>("skill-route")
            .Transient<ChatToolRiskAssessSkill>("chat-tool-risk-assess")
            .Transient<ConversationChatKindPolicy, GuideChatKindPolicy, DemoChatKindPolicy, TeamDemoChatKindPolicy,
                ScheduledChatKindPolicy, BackgroundAssistantChatKindPolicy, HealthEndpoints, HostLifecycleEndpoints, RunEndpoints, ChatEndpoints, ProjectEndpoints, SettingsEndpoints, McpBundleEndpoints,
                ChatCompletionEndpoints, FileSystemEndpoints, FilePreviewEndpoints, GitEndpoints, MemoryEndpoints,
                SkillEndpoints, BrowserAccessEndpoints, UsageEndpoints, HistoryCheckpointEndpoints, UpdateEndpoints,
                AppGuideEndpoints, ScheduleEndpoints, AppReadTool, AppChatsTool, AppRunsTool, AppProjectsTool, AppSecurityTool, AppSubtaskTool, AppSubtaskWaitTool, AppSubtaskStopTool,
                AppAskUserTool, AppBundleTool, AppAssistantPublishSuggestionsTool, AppToolSearchTool, AppCallToolTool, AppContextCompactTool, AppResourcesTool, AppMemoryTool,
                AppInstructionsTool, AppSkillSearchTool, AppSkillRunTool, AppSkillsTool, AppNavigateTool, AppThemeTool, AppScheduleTool, AppPlanTool,
                AssistToolSessionFactory, DefaultToolSessionFactory, DirectoryFilePreviewFormat, ArchiveFilePreviewFormat, MediaFilePreviewFormat,
                MarkupFilePreviewFormat>(Tag.Unique)
            .Transient<AppToolSessionFactory>(Tag.Type)
            .Bind<IForkedSkillExecutor>().To<AppSubtaskTool>()
            .Transient((
                [Tag("base")] IChatCompletionClient baseClient,
                ILogger<RetryingChatCompletionClient> retryLogger,
                IChatTransportPolicy transportPolicy,
                IChatTransportActivity transportActivity,
                ITokenUsageMeter usageMeter,
                IContextTokenEstimator usageEstimator,
                IPromptPrefixTracker prefixes, IAdaptiveContextPolicy contextPolicy) =>
                new MeteringChatCompletionClient(
                    new RetryingChatCompletionClient(baseClient, retryLogger, transportPolicy, transportActivity),
                    usageMeter, usageEstimator, prefixes, contextPolicy));
}
