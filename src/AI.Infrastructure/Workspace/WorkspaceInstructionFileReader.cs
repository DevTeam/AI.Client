namespace AI.Infrastructure.Workspace;

using System.Text;
using AI.Application.Instructions;
using AI.FileSystem;

/// <summary>
/// Reads AGENTS.md and CLAUDE.md at the root of each granted directory, and lists the ones deeper
/// in the tree. A root file applies to everything below it and is sent whole; a nested file applies
/// to its own subtree, so only its path is sent and the model reads it when its work takes it there.
/// </summary>
public sealed class WorkspaceInstructionFileReader(IFileSystem files, IPath paths) : IInstructionFileReader
{
    public static readonly IReadOnlyList<string> FileNames = ["AGENTS.md", "CLAUDE.md"];

    /// <summary>How deep below a root a nested file is still listed: a monorepo package, not a copy of the disk.</summary>
    private const int NestedDepth = 4;

    /// <summary>How many nested files are listed; the rest are reported as a count.</summary>
    private const int NestedLimit = 40;

    /// <summary>
    /// How far back a cut file is trimmed to its last line break. A fragment longer than this is kept
    /// rather than losing the text, since a rule can be long.
    /// </summary>
    private const int TrailingLineBytes = 4_096;

    /// <summary>Directories that never hold project rules, and are large enough to cost a walk of their own.</summary>
    internal static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", "bin", "obj", "node_modules", "packages", "vendor",
        "__pycache__", ".venv", "target", "dist", "build", ".next", ".nuxt"
    };

    public async Task<InstructionFiles> ReadAsync(IReadOnlyList<string> roots, CancellationToken cancellationToken) =>
        await ReadAsync(roots, [], cancellationToken);

    public async Task<InstructionFiles> ReadAsync(IReadOnlyList<string> roots, IReadOnlyList<string> targetPaths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(targetPaths);
        var distinct = roots.Distinct(Comparer(paths)).ToArray();
        var found = new List<InstructionFile>();
        foreach (var root in distinct)
        foreach (var name in FileNames)
        {
            if (await ReadAsync(Path.Combine(root, name), cancellationToken) is { } file) found.Add(file);
        }
        var chain = await ReadChainAsync(distinct, targetPaths, found, cancellationToken);
        var nested = await FindNestedAsync(distinct, [.. found, .. chain], cancellationToken);
        return new InstructionFiles(found, nested.Paths, nested.Truncated, chain);
    }

    /// <summary>
    /// The instruction files from a root down to each directory the run names as its target, read
    /// whole. A nested skill and the rules of its subtree then apply together: the skill is chosen by
    /// the path, and the rules that path inherits are already in the prompt instead of being one more
    /// file the model has to think to look for. The walk stops at a skipped directory, at a link, and
    /// at the read limit, and a file the roots already carry is not read twice.
    /// </summary>
    private async Task<IReadOnlyList<InstructionFile>> ReadChainAsync(IReadOnlyList<string> roots,
        IReadOnlyList<string> targetPaths, IReadOnlyList<InstructionFile> rootFiles, CancellationToken cancellationToken)
    {
        var comparer = Comparer(paths);
        var seen = new HashSet<string>(rootFiles.Select(file => file.Path), comparer);
        var chain = new List<InstructionFile>();
        foreach (var path in targetPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path)) continue;
            string target;
            try { target = Path.GetFullPath(path); }
            catch (ArgumentException) { continue; }
            // A link is in the chain only as the path it resolves to, which is how the ancestor walk
            // stays inside the granted root.
            foreach (var root in roots.OrderByDescending(root => root.Length))
            {
                if (!IsBelow(root, target)) continue;
                for (var directory = Path.TrimEndingDirectorySeparator(target);
                     directory is not null && !comparer.Equals(directory, root);
                     directory = Path.GetDirectoryName(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Skipped(Path.GetRelativePath(root, directory))) break;
                    foreach (var name in FileNames)
                    {
                        var file = Path.Combine(directory, name);
                        if (!seen.Add(file)) continue;
                        if (await ReadAsync(file, cancellationToken) is { } found) chain.Add(found);
                    }
                }
                break;
            }
        }
        // Outermost first: a file read last is the one closest to the work, and it says so by order.
        return chain.OrderBy(file => file.Path.Count(character => character is '/' or '\\'))
            .ThenBy(file => file.Path, comparer).ToArray();
    }

    private static bool Skipped(string relativePath) =>
        relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Any(SkippedDirectories.Contains);

    private static bool IsBelow(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." || !Path.IsPathRooted(relative)
            && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// The text of the bytes read, kept whole where the read limit cut it. A byte run can end inside a
    /// UTF-8 character, which a plain decode would turn into a replacement character, and it can end
    /// inside a rule, which would read as a rule the file does not state. An incomplete character is
    /// therefore dropped, and a cut that ends near a line break is trimmed back to it.
    /// </summary>
    /// <remarks>Only a cut is trimmed: a file read whole is decoded exactly as it is.</remarks>
    private static string Decode(byte[] buffer, int read, bool cut)
    {
        if (!cut) return Encoding.UTF8.GetString(buffer, 0, read);
        var decoder = Encoding.UTF8.GetDecoder();
        var chars = new char[decoder.GetCharCount(buffer, 0, read, false)];
        var count = decoder.GetChars(buffer, 0, read, chars, 0, false);
        var text = new string(chars, 0, count);
        var lineBreak = text.LastIndexOf('\n');
        return lineBreak > 0 && text.Length - lineBreak <= TrailingLineBytes ? text[..lineBreak] : text;
    }

    private async Task<InstructionFile?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var entry = await files.GetEntryAsync(path, cancellationToken);
        if (entry is null || entry.IsDirectory) return null;
        try
        {
            await using var stream = await files.OpenReadAsync(path, cancellationToken);
            if (stream is null) return null;
            var cut = stream.Length > InstructionFile.ReadLimitBytes;
            var buffer = new byte[Math.Min(stream.Length, InstructionFile.ReadLimitBytes)];
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
            var text = Decode(buffer, read, cut).TrimStart('\uFEFF').Trim();
            return text.Length > 0 ? new InstructionFile(path, text, cut) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be read now is simply absent from this run; the next run tries again.
            return null;
        }
    }

    /// <summary>
    /// The nested files below the roots, nearest first, each listed once and never one that the
    /// roots already send. The walk is bounded by depth and count, skips build and dependency
    /// directories, and never enters a link, so a link back up the tree cannot make it endless.
    /// </summary>
    private async Task<(IReadOnlyList<string> Paths, bool Truncated)> FindNestedAsync(IReadOnlyList<string> roots,
        IReadOnlyList<InstructionFile> rootFiles, CancellationToken cancellationToken)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(Comparer(paths));
        var rootSet = new HashSet<string>(roots, Comparer(paths));
        foreach (var file in rootFiles) seen.Add(file.Path);
        var pending = new Queue<(string Path, int Depth)>(roots.Select(root => (root, 0)));
        var truncated = false;
        var options = new FileEnumerationOptions(SkipInaccessible: true, AttributesToSkip: FileAttributes.System,
            SkipReparsePoints: true);
        while (pending.TryDequeue(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<FileSystemEntry> entries;
            try
            {
                entries = await files.ListEntriesAsync(current.Path, options, cancellationToken);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // One unreadable directory does not cost the caller every other file.
                continue;
            }
            foreach (var entry in entries)
            {
                if (entry.IsDirectory)
                {
                    if (current.Depth + 1 <= NestedDepth && !SkippedDirectories.Contains(entry.Name))
                        pending.Enqueue((entry.Path, current.Depth + 1));
                    continue;
                }
                if (!FileNames.Contains(entry.Name, Comparer(paths)) || !seen.Add(entry.Path)) continue;
                // A file directly in a root is a root file: it was read whole above, or it was empty
                // or unreadable and is therefore absent this run. Listing it as a subtree rule is false.
                if (rootSet.Contains(Path.GetDirectoryName(entry.Path) ?? string.Empty)) continue;
                if (found.Count == NestedLimit)
                {
                    truncated = true;
                    continue;
                }
                found.Add(entry.Path);
            }
        }
        // Nearest first: a file a few levels down is more likely to concern the work at hand.
        return (found.OrderBy(path => path.Count(character => character is '/' or '\\'))
            .ThenBy(path => path, Comparer(paths)).ToArray(), truncated);
    }

    private static StringComparer Comparer(IPath paths) => paths.IsCaseSensitive
        ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}
