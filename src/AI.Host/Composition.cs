// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Host;

using System.Diagnostics;
using Pure.DI;
using Pure.DI.MS;
using Server.CommandLine;

/// <summary>Parses the command line and starts the server it describes.</summary>
internal sealed partial class CommandLineComposition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Server.CommandLine.Composition", "AI.Acp.Composition")
            .Hint(Hint.Comments, "Off")
            .Hint(Hint.Resolve, "Off")
            .Hint(Hint.ThreadSafe, "Off")
            .Root<ICommandLineApplication>(nameof(Root))
            .Transient<StandaloneCommand, OpenCommand, AcpCommand>(Tag.Unique)
            .Transient<HostStatus, BrowserOpener, HostProcess, WebAppLauncher, ServerRunner, HostRunner, HostTray, HostConnectorFactory>();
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
