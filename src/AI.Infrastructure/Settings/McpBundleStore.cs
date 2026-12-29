namespace AI.Infrastructure.Settings;

using AI.Application.Settings;
using AI.Bundles;
using AI.Contracts.Settings;
using AI.FileSystem;
using Storage;
using System.IO.Compression;
using System.Text.Json;

public sealed class McpBundleStore(IFileSystem files, IPath paths, IUserStorageLocation location,
    IMcpBundleReader reader, IGlobalSettingsService settings) : IMcpBundleStore, IDisposable
{
    private readonly AsyncGate _changes = new();
    private string Root => paths.Combine(location.RootDirectory, "mcp-bundles");

    public void Dispose() => _changes.Dispose();

    private async Task RejectLinkAsync(string path, CancellationToken token)
    {
        if ((await files.GetAttributesAsync(path, token)).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Cannot manage a linked bundle directory.");
    }

    public async Task<IReadOnlyList<McpBundleInfo>> ListAsync(CancellationToken token)
    {
        var root = Root;
        if (!await files.DirectoryExistsAsync(root, token)) return [];
        await RejectLinkAsync(root, token);
        var result = new List<McpBundleInfo>();
        foreach (var file in await files.ListFilesAsync(root, "*.json", token))
        {
            if (!Guid.TryParseExact(paths.GetFileNameWithoutExtension(file), "N", out var id)) continue;
            try
            {
                await RejectLinkAsync(file, token);
                if (await files.GetEntryAsync(file, token) is not { Length: < 512000 }) continue;
                var json = await files.ReadTextAsync(file, token);
                if (json != null && JsonSerializer.Deserialize<McpBundleInfo>(json) is { } item && item.Id == id)
                    result.Add(item);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A damaged receipt must not hide the other installations.
            }
        }
        return result;
    }

    public async Task<McpBundleInfo> ImportAsync(byte[] content, string? digest, string? projectRoot, CancellationToken token)
    {
        using var archive = new ZipArchive(new MemoryStream(content));
        var plan = reader.Inspect(archive, content);
        var info = new McpBundleInfo(Guid.Empty, plan.Name, plan.Version, plan.Command, plan.Arguments,
            plan.RequiresRoot, plan.Sha256, plan.Files, plan.Bytes);
        if (digest == null) return info;
        if (digest != plan.Sha256) throw new InvalidDataException("File changed. Inspect it again.");
        if (plan.RequiresRoot && (string.IsNullOrWhiteSpace(projectRoot) || !paths.IsFullyQualified(projectRoot)
            || !await files.DirectoryExistsAsync(projectRoot, token)))
            throw new InvalidDataException("Select an existing absolute project directory on the host.");

        using var lease = await _changes.EnterAsync(token);
        var root = Root;
        await files.CreateDirectoryAsync(root, true, token);
        await RejectLinkAsync(root, token);
        if ((await ListAsync(token)).Any(item => item.Sha256 == digest))
            throw new InvalidOperationException("Already installed.");
        var id = Guid.NewGuid();
        info = info with { Id = id };
        var directory = paths.Combine(root, id.ToString("N"));
        var receipt = directory + ".json";
        await files.CreateDirectoryAsync(directory, true, token);
        try
        {
            await ExtractAsync(archive, directory, token);
            var args = plan.Arguments.Select(arg => arg.Replace("${__dirname}", directory)
                .Replace("${user_config.project_root}", projectRoot)).ToArray();
            var server = new McpServerSettings(id, plan.Name + " (MCPB)", "Stdio", false, "Ask", null,
                plan.Command, args, directory, [], false);
            await files.WriteTextAsync(receipt, JsonSerializer.Serialize(info), token);
            await settings.UpsertMcpServerAsync(server, null, CancellationToken.None);
            return info;
        }
        catch
        {
            await files.DeleteFileAsync(receipt, CancellationToken.None);
            await files.DeleteDirectoryAsync(directory, true, CancellationToken.None);
            throw;
        }
    }

    private async Task ExtractAsync(ZipArchive archive, string directory, CancellationToken token)
    {
        var buffer = new byte[65536];
        foreach (var file in archive.Entries)
        {
            if (file.FullName.EndsWith('/')) continue;
            var path = paths.GetFullPath(file.FullName, directory);
            if (!paths.IsInside(path, directory, true)) throw new InvalidDataException("Invalid archive path.");
            await files.CreateDirectoryAsync(paths.GetDirectoryName(path)!, true, token);
            await using var input = file.Open();
            await using var output = await files.OpenWriteAsync(path, token);
            for (var remaining = file.Length; remaining > 0;)
            {
                var count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
                if (count == 0) throw new InvalidDataException("Truncated entry.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                remaining -= count;
            }
            if (input.ReadByte() != -1) throw new InvalidDataException("Invalid entry length.");
        }
    }

    public async Task<McpBundleInfo> UpdateAsync(Guid id, string previousDigest, byte[] content, string digest,
        string? projectRoot, CancellationToken token)
    {
        var next = await ImportAsync(content, null, null, token);
        using var lease = await _changes.EnterAsync(token);
        var old = (await ListAsync(token)).SingleOrDefault(item => item.Id == id);
        if (old == null || id == Guid.Empty || McpComponents.IsHostProvided(id) || old.Sha256 != previousDigest
            || old.Sha256 == digest || next.Sha256 != digest || old.Name != next.Name)
            throw new InvalidOperationException("Expected a different reviewed release of the same installed bundle.");
        var directory = paths.Combine(Root, id.ToString("N"));
        await RejectLinkAsync(directory, token);
        var server = (await settings.GetAsync(token)).McpServers.SingleOrDefault(item => item.Id == id);
        if (server == null || server.Enabled || server.WorkingDirectory != directory)
            throw new InvalidOperationException("Disable the original bundle server and stop active sessions before updating.");
        if (next.RequiresRoot && (string.IsNullOrWhiteSpace(projectRoot) || !paths.IsFullyQualified(projectRoot)
            || !await files.DirectoryExistsAsync(projectRoot, token)))
            throw new InvalidDataException("Select a trusted absolute project directory.");
        next = next with { Id = id };
        var args = next.Arguments.Select(arg => arg.Replace("${__dirname}", directory)
            .Replace("${user_config.project_root}", projectRoot)).ToArray();
        var stage = directory + ".stage-" + Guid.NewGuid().ToString("N");
        var backup = directory + ".old-" + Guid.NewGuid().ToString("N");
        var receipt = directory + ".json";
        await files.CreateDirectoryAsync(stage, true, token);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content));
            await ExtractAsync(archive, stage, token);
            await files.MoveDirectoryAsync(directory, backup, token);
            try
            {
                await files.MoveDirectoryAsync(stage, directory, CancellationToken.None);
                await files.WriteTextAsync(receipt, JsonSerializer.Serialize(next), CancellationToken.None);
                await settings.UpsertMcpServerAsync(server with { Command = next.Command, Arguments = args }, server, CancellationToken.None);
            }
            catch
            {
                if (await files.DirectoryExistsAsync(directory, CancellationToken.None))
                    await files.MoveDirectoryAsync(directory, stage, CancellationToken.None);
                await files.MoveDirectoryAsync(backup, directory, CancellationToken.None);
                await files.WriteTextAsync(receipt, JsonSerializer.Serialize(old), CancellationToken.None);
                throw;
            }
            await files.DeleteDirectoryAsync(backup, true, CancellationToken.None);
            return next;
        }
        finally
        {
            if (await files.DirectoryExistsAsync(stage, CancellationToken.None))
                await files.DeleteDirectoryAsync(stage, true, CancellationToken.None);
        }
    }

    public async Task RemoveAsync(Guid id, CancellationToken token)
    {
        using var lease = await _changes.EnterAsync(token);
        if (id == Guid.Empty || McpComponents.IsHostProvided(id) || !(await ListAsync(token)).Any(item => item.Id == id))
            throw new InvalidOperationException("Unknown user bundle.");
        var directory = paths.Combine(Root, id.ToString("N"));
        var exists = await files.DirectoryExistsAsync(directory, token);
        if (exists) await RejectLinkAsync(directory, token);
        var server = (await settings.GetAsync(token)).McpServers.SingleOrDefault(item => item.Id == id);
        if (server != null)
        {
            if (server.Enabled) throw new InvalidOperationException("Disable the server and stop active sessions first.");
            await settings.RemoveMcpServerAsync(id, server, token);
        }
        if (exists) await files.DeleteDirectoryAsync(directory, true, CancellationToken.None);
        await files.DeleteFileAsync(directory + ".json", CancellationToken.None);
    }
}
