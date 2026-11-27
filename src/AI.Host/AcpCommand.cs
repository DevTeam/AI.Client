namespace AI.Host;

using System.CommandLine;
using Acp;
using Server.CommandLine;

/// <summary>
/// <c>AI.Host acp</c>: an Agent Client Protocol agent on stdin and stdout for an editor that starts it
/// (docs/42-ide-integration-acp.md). It runs no server of its own; it drives the Host that owns the
/// data directory, starting one when none runs.
/// </summary>
internal sealed class AcpCommand(
    RootCommand rootCommand,
    IServerCommandLine serverCommandLine,
    IHostConnectorFactory connectors,
    IAcpServer server) : IInitializable
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        var command = new Command("acp", "Serve the Agent Client Protocol on stdin and stdout for an editor, using the Host of the data directory.");
        var embedded = new Option<bool>("--embedded-host")
        {
            Description = "Start a local web Host without a tray icon if the data directory does not already have a Host."
        };
        command.Options.Add(embedded);
        serverCommandLine.AddDataDirectoryTo(command);
        command.SetAction(async (result, token) =>
        {
            // stdout carries protocol messages only; everything else goes to stderr.
            var log = Console.Error;
            try
            {
                await server.RunAsync(connectors.Create(serverCommandLine.DataDirectory(result), result.GetValue(embedded)),
                    Console.OpenStandardInput(), Console.OpenStandardOutput(), log, token);
                return 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return 0;
            }
        });
        rootCommand.Subcommands.Add(command);
        return Task.CompletedTask;
    }
}
