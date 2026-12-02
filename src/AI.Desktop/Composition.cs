// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Desktop;

using System.Diagnostics;
using AI.Infrastructure.Instances;
using AI.Updates;
using Pure.DI;
using Pure.DI.MS;

/// <summary>Parses the command line and starts the desktop app it describes.</summary>
internal sealed partial class CommandLineComposition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Server.CommandLine.Composition")
            .Hint(Hint.Comments, "Off")
            .Hint(Hint.Resolve, "Off")
            .Hint(Hint.ThreadSafe, "Off")
            .Root<Server.CommandLine.ICommandLineApplication>(nameof(Root))
            .Transient<DesktopCommand>(Tag.Unique)
            .Transient<DesktopRunner, SharedHostLocator, SingleInstance, WindowsForegroundHandoff>();
}

/// <summary>The server graph for one run; also ASP.NET's service provider factory.</summary>
internal sealed partial class ServerComposition : ServiceProviderFactory<ServerComposition>
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Contracts.Composition", "AI.Server.AspNetComposition")
            .Hint(Hint.Comments, "Off")
            .Root<Server.Hosting.IAiClientServer>(nameof(Server));
}

/// <summary>The window over the running server.</summary>
internal sealed partial class UiComposition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Server.NativeFileSystemComposition")
            .Hint(Hint.Comments, "Off")
            .Hint(Hint.Resolve, "Off")
            .Hint(Hint.ThreadSafe, "Off")
            .Root<App>(nameof(App))
            .Arg<DesktopStart>("start")
            .Arg<IInstanceClaim>("instance")
            .Singleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(65) })
            .Singleton<App>()
            // One update manager for the process, whatever number of windows shows it.
            .Singleton<DesktopUpdates>()
            .Transient<UpdateManagerFactory, PublishedUpdateFeed, UpdateInstaller, UpdateInstallationProvider,
                MainWindow, ProcessSignals, JsonWindowPlacementStore, JsonWorkspaceLocationStore,
                JsonThemePreferenceStore, JsonClientSettingsStore, JsonUiStateStore, WindowsTaskbarBadge, WindowsFrameTheme, WebView2FileDropBridge,
                WebView2Spellcheck>();
}
