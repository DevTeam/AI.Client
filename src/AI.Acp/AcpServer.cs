namespace AI.Acp;

using System.Text;
using Agent;
using Host;
using JsonRpc;
using Protocol;

public sealed class AcpServer(
    IHostApiFactory apiFactory,
    IWorkspaceProjects projects,
    IPromptContentBuilder promptContent,
    IToolCallDescriber describer,
    IClientMcpServers mcpServers,
    ISessionOptions options,
    ISkillCommands commands,
    IUserPromptForms forms) : IAcpServer
{
    public async Task RunAsync(IHostConnector connector, Stream input, Stream output, TextWriter log, CancellationToken cancellationToken)
    {
        // UTF-8 without a byte order mark: a BOM in front of the first message is not JSON.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var reader = new StreamReader(input, encoding);
        await using var writer = new StreamWriter(output, encoding) { AutoFlush = false };
        using var agent = new AcpAgent(connector, apiFactory, projects, promptContent, describer, mcpServers, options, commands, forms, log);
        using var connection = new JsonRpcConnection(reader, writer, log, agent, AcpJson.Options);
        await connection.RunAsync(cancellationToken);
    }
}
