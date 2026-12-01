namespace AI.Contracts;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Identifies the build of the Host by the files it serves, so that a client which bundles its own
/// Host recognises a running one from another build instead of reusing it.
/// </summary>
/// <remarks>
/// A version number cannot serve: every build of the plugin carries Host <c>1.0.0.0</c>, and a build
/// that changes only the UI changes no assembly version at all. The identifier is therefore taken
/// from the stamps of the files that make the build — the product's own assemblies, the Web UI under
/// <c>wwwroot</c> and <c>appsettings*.json</c> — which change whenever one of them is rebuilt or
/// republished.
///
/// It is a provenance mark, not a security check: a stamp is enough to tell two builds apart, and
/// reading it costs one directory walk instead of hashing a few hundred megabytes at every start.
/// </remarks>
public static class HostBuildId
{
    /// <summary>The identifier of the build in <paramref name="directory"/>, or null when it holds no Host.</summary>
    public static string? Of(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        // The product's own assemblies, not the shared framework's: their stamps follow the build.
        var stamps = Files(directory, SearchOption.TopDirectoryOnly, name =>
            name.StartsWith("AI.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        stamps.AddRange(Files(directory, SearchOption.TopDirectoryOnly, name =>
            name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));

        // The Web UI is what a client shows, and a build that changes only the styles changes nothing else.
        stamps.AddRange(Files(Path.Combine(directory, "wwwroot"), SearchOption.AllDirectories, _ => true));

        return stamps.Count == 0 ? null : From(stamps);
    }

    /// <summary>The identifier of a build described by its file stamps; pure, so it is testable on its own.</summary>
    public static string From(IEnumerable<(string Name, long Size, long Ticks)> stamps)
    {
        ArgumentNullException.ThrowIfNull(stamps);
        var manifest = new StringBuilder();
        foreach (var stamp in stamps.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            manifest.Append(stamp.Name).Append('\n').Append(stamp.Size).Append('\n').Append(stamp.Ticks).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())))[..32];
    }

    private static List<(string Name, long Size, long Ticks)> Files(string root, SearchOption option, Func<string, bool> include)
    {
        var stamps = new List<(string, long, long)>();
        if (!Directory.Exists(root)) return stamps;
        foreach (var file in Directory.EnumerateFiles(root, "*", option))
        {
            if (!include(Path.GetFileName(file))) continue;
            var info = new FileInfo(file);
            stamps.Add((Path.GetRelativePath(root, file).Replace('\\', '/'), info.Length, info.LastWriteTimeUtc.Ticks));
        }

        return stamps;
    }
}
