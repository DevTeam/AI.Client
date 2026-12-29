namespace AI.Infrastructure.Tools;

using AI.FileSystem;
using Application.Schemas;
using Application.Tools;
using Contracts.Settings;
using Contracts.Tools;
using ModelContextProtocol.Client;

/// <summary>AI.Assist keeps its Roslyn sessions between turns of the same chat branch.</summary>
public sealed class AssistToolSessionFactory(
    IToolResultModelProjector projector,
    IJsonSchemaCache schemas,
    IToolEnvironment environment,
    IFileSystem files,
    IAssistSessionPool pool, IPath paths, AI.Application.Settings.IMcpComponentCatalog components) : IMcpServerConnection
{
    public Guid ServerId => McpComponents.Assist.Id;

    public async Task<IToolSession> OpenAsync(IReadOnlyList<ToolDirectoryGrant> directoryGrants,
        ToolRunContext run, CancellationToken cancellationToken)
    {
        if (run.IsDiscovery)
        {
            // The CLI requires a root even for tools/list. Never expose the host working directory.
            var directory = paths.Combine(Path.GetTempPath(), $"ai-assist-discovery-{Guid.NewGuid():N}");
            await files.CreateDirectoryAsync(directory, true, cancellationToken);
            try
            {
                return await ConnectAsync([new(directory, true, ["read"])], run, cancellationToken);
            }
            finally
            {
                await files.DeleteDirectoryAsync(directory, false, CancellationToken.None);
            }
        }

        return await ConnectAsync(directoryGrants, run, cancellationToken);
    }

    // CLI beta01 enumerates every ancestor up to the first repository marker. A denied
    // parent (including Windows compatibility junctions) would terminate the whole process.
    private async Task<bool> CanLocateRepositoryAsync(string root, CancellationToken token)
    {
        try
        {
            if (!paths.IsFullyQualified(root) || !await files.DirectoryExistsAsync(root, token)) return false;
            for (var path = paths.GetFullPath(root); path is not null; path = paths.GetDirectoryName(path))
            {
                token.ThrowIfCancellationRequested();
                var marker = paths.Combine(path, ".git");
                if (await files.DirectoryExistsAsync(marker, token) || await files.FileExistsAsync(marker, token)
                    || (await files.ListFilesAsync(path, "*.slnx", token)).Count > 0
                    || (await files.ListFilesAsync(path, "*.sln", token)).Count > 0) break;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<IToolSession> ConnectAsync(IReadOnlyList<ToolDirectoryGrant> directoryGrants,
        ToolRunContext run, CancellationToken cancellationToken)
    {
        var discovery = run.IsDiscovery;
        var assembly = (await components.GetAsync(cancellationToken))[ServerId].Executable;
        List<string> arguments = [assembly, "mcp"];
        var editable = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var grant in directoryGrants)
        {
            if (!grant.Recursive || !grant.Capabilities.Contains("read", StringComparer.OrdinalIgnoreCase)) continue;
            if (!discovery && !await CanLocateRepositoryAsync(grant.Root, cancellationToken)) continue;
            var canEdit = grant.Capabilities.Contains("edit", StringComparer.OrdinalIgnoreCase);
            if (canEdit) editable.Add(paths.TrimEndingDirectorySeparator(paths.GetFullPath(grant.Root)));
            arguments.Add(canEdit ? "--writable-root" : "--root");
            arguments.Add(grant.Root);
        }

        // With no explicit roots the CLI would serve the host working directory.
        if (arguments.Count == 2)
        {
            if (run.ChatId != Guid.Empty && run.ProjectId != Guid.Empty && !run.IsSubtask)
                await pool.InvalidateAsync(run);
            return new McpToolSession((_, _) => throw new InvalidOperationException(), () => ValueTask.CompletedTask,
                [], ServerId, ToolRef.BuiltInPrefix, false, projector, schemas);
        }

        Task<AssistConnection> Start() => StartAsync(arguments, editable, discovery, cancellationToken);
        if (discovery || run.ChatId == Guid.Empty || run.ProjectId == Guid.Empty || run.IsSubtask)
            return (await Start()).Session;

        var fingerprint = System.Text.Json.JsonSerializer.Serialize(new { arguments, directoryGrants });
        return await pool.RentAsync(run, fingerprint, Start, cancellationToken);
    }

    private async Task<AssistConnection> StartAsync(List<string> arguments, HashSet<string> editable,
        bool discovery, CancellationToken cancellationToken)
    {
        var variables = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        foreach (var key in new[] { "SystemRoot", "TEMP", "TMP", "DOTNET_ROOT", "LOCALAPPDATA", "APPDATA", "ProgramFiles" })
            if (Environment.GetEnvironmentVariable(key) is { } value) variables[key] = value;
        var transport = environment.Launch(new ToolProcessLaunch("AI.Assist", "dotnet", arguments,
            AppContext.BaseDirectory, variables, false, TimeSpan.FromMilliseconds(500)));
        var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        try
        {
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            var descriptors = tools.Where(tool => discovery || editable.Count > 0 || tool.Name != "apply_change").Select(tool => tool.ProtocolTool).ToArray();
            foreach (var tool in descriptors.Where(tool => tool.Name == "session_load"))
            {
                tool.Description = "Runs a design-time MSBuild evaluation that can execute project code outside the sandbox. " + tool.Description;
                tool.Annotations = new() { ReadOnlyHint = false, OpenWorldHint = true };
            }

            if (discovery)
            {
                await client.DisposeAsync();
                return new AssistConnection(new McpToolSession((_, _) => throw new InvalidOperationException("Discovery only lists tools."),
                    () => ValueTask.CompletedTask, descriptors, ServerId, ToolRef.BuiltInPrefix, false, projector, schemas), Task.CompletedTask);
            }

            var session = new McpToolSession(client, descriptors, ServerId, ToolRef.BuiltInPrefix, false, projector, schemas);
            return new AssistConnection(new AssistChangeSession(session, editable, files, paths), client.Completion);
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }
}
