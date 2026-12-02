// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
namespace AI.Acp.Tests;

using System.Diagnostics;
using Pure.DI;
using Pure.DI.MS;

/// <summary>A Host built the way AI.Host builds it, for the end-to-end tests.</summary>
internal sealed partial class HostComposition : ServiceProviderFactory<HostComposition>
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Contracts.Composition", "AI.Server.AspNetComposition")
            .Hint(Hint.Comments, "Off")
            .Root<AI.Server.Hosting.IAiClientServer>(nameof(Server));
}

/// <summary>The ACP adapter as AI.Host composes it.</summary>
internal sealed partial class AcpComposition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .DependsOn("AI.Contracts.Composition", "AI.Acp.Composition")
            .DependsOn("AI.Server.NativeFileSystemComposition")
            .Hint(Hint.Comments, "Off")
            .Hint(Hint.Resolve, "Off")
            .Root<IAcpServer>(nameof(Server))
            .Root<AI.Acp.Agent.IToolCallDescriber>(nameof(Describer));
}
