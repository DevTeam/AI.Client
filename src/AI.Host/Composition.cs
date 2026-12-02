// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Host;

using System.Diagnostics;
using Pure.DI;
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
