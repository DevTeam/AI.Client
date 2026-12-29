namespace AI.Bundles;

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

public sealed record BundlePlan(string Name, string Version, string Command, string[] Arguments,
    bool RequiresRoot, string Sha256, int Files, long Bytes);

public interface IMcpBundleReader
{
    BundlePlan Inspect(ZipArchive archive, byte[] content);
}

public sealed class McpBundleReader : IMcpBundleReader
{
    public const int ManifestLimit = 512 * 1024;
    public const int Limit = 24 * 1024 * 1024;

    public BundlePlan Inspect(ZipArchive archive, byte[] content)
    {
        if (content.Length > Limit || archive.Entries.Count > 4096)
            throw new InvalidDataException("Bundle exceeds 24 MiB or 4096 entries.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in archive.Entries)
        {
            var path = file.FullName;
            if (path.Length > 400 || !names.Add(path.TrimEnd('/')) ||
                (file.ExternalAttributes >> 16 & 0xf000) is not (0 or 0x8000 or 0x4000)
                || (file.ExternalAttributes & 0x400) != 0)
                throw new InvalidDataException("Duplicate, linked or unsupported archive entry.");
            foreach (var part in path.TrimEnd('/').Split('/'))
            {
                var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (part.Length is 0 or > 200 || part.EndsWith('.') || part.EndsWith(' ')
                    || part.Any(c => char.IsControl(c) || @"\:<>""|?*".Contains(c))
                    || stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4
                        && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                        && "0123456789\u00b9\u00b2\u00b3".Contains(stem[3])))
                    throw new InvalidDataException("Unsafe archive path.");
            }
            if (file.Length < 0 || file.Length > 160 * 1024 * 1024 - total)
                throw new InvalidDataException("Bundle exceeds 160 MiB expanded.");
            total += file.Length;
        }
        var manifest = archive.GetEntry("manifest.json");
        if (manifest is not { Length: > 0 and <= ManifestLimit })
            throw new InvalidDataException("Expected a nonempty manifest.json up to 512 KiB.");
        using var stream = manifest.Open();
        var bytes = new byte[manifest.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Invalid manifest size.");
        var data = JsonElement.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var server = data.GetProperty("server");
        var config = server.GetProperty("mcp_config");
        var entry = server.GetProperty("entry_point").GetString();
        var command = config.GetProperty("command").GetString();
        var args = config.GetProperty("args").EnumerateArray().Select(a => a.GetString() ?? "").ToArray();
        var root = data.TryGetProperty("user_config", out var user) && user.EnumerateObject().Any();
        var name = data.GetProperty("name").GetString();
        var version = data.GetProperty("version").GetString();
        if (data.GetProperty("manifest_version").GetString() is not ("0.3" or "0.2")
            || name is not { Length: > 0 and <= 100 } || version is not { Length: > 0 and <= 80 }
            || name.Any(char.IsControl) || version.Any(char.IsControl)
            || entry is null || entry.Contains("${") || archive.GetEntry(entry) is not { Length: > 0 } || entry.EndsWith('/')
            || (server.GetProperty("type").GetString(), command) is not (("binary", "dotnet") or ("node", "node") or ("python", "python"))
            || args.Length is 0 or > 64 || args[0] != "${__dirname}/" + entry
            || config.EnumerateObject().Any(p => p.Name is not ("command" or "args"))
            || root && (user.EnumerateObject().Count() != 1 || user.GetProperty("project_root").GetProperty("type").GetString() != "directory")
            || args.Any(a => a.Length > 2048 || a.Any(char.IsControl)
                || a.Replace("${__dirname}", "").Replace(root ? "${user_config.project_root}" : "${__dirname}", "").Contains("${")))
            throw new InvalidDataException("Unsupported MCPB stdio configuration. Use dotnet, node or python with a packaged entry point and optional project_root.");
        return new(name, version, command, args, root, Convert.ToHexString(SHA256.HashData(content)), names.Count, total);
    }
}
