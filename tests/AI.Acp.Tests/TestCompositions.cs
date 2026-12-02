// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
namespace AI.Acp.Tests;

using System.Diagnostics;
using Pure.DI;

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
