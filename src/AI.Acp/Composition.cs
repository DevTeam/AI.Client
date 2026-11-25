// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Acp;

using System.Diagnostics;
using Agent;
using Host;
using Pure.DI;

/// <summary>
/// The ACP adapter's services. An executable links this file, builds on it with
/// <c>DependsOn("AI.Acp.Composition")</c> and hands <see cref="IAcpServer"/> an
/// <see cref="IHostConnector"/>, which only it can implement because only it knows how to start a Host.
/// </summary>
internal sealed class Composition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup(kind: CompositionKind.Internal)
            .Hint(Hint.Comments, "Off")
            .Transient<AcpServer, HostApiFactory, WorkspaceProjects, PromptContentBuilder, ToolCallDescriber, ClientMcpServers, SessionOptions, SkillCommands, UserPromptForms>();
}
