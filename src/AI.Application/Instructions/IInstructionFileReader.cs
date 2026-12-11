namespace AI.Application.Instructions;

/// <summary>A found instruction file; <c>Truncated</c> is true when it was larger than the read limit.</summary>
public sealed record InstructionFile(string Path, string Text, bool Truncated)
{
    /// <summary>
    /// How much of an instruction file a run reads. The limit bounds a single run independently of the
    /// model window, and the model is told when its file was cut there.
    /// </summary>
    public const int ReadLimitBytes = 64 * 1024;
}

/// <summary>
/// What the granted roots hold. <paramref name="Root"/> files are read, because they apply to
/// everything below them; <paramref name="Chain"/> files are the ones above the directories this
/// run names as its target, read whole because they apply to that work; <paramref name="Nested"/>
/// files are only listed by path, because one deep in a subtree applies to that subtree alone and
/// the model reads it when its work takes it there.
/// </summary>
/// <param name="TruncatedNested">True when more nested files exist than were listed.</param>
public sealed record InstructionFiles(IReadOnlyList<InstructionFile> Root, IReadOnlyList<string> Nested,
    bool TruncatedNested = false, IReadOnlyList<InstructionFile>? Chain = null)
{
    public static InstructionFiles Empty { get; } = new([], []);
}

/// <summary>
/// Finds instruction files such as AGENTS.md at the roots of a project's directory grants, at the
/// directories above the paths a run names as its target, and the deeper ones below the roots. They
/// are read on every run, so an edit to the file applies to the next model request.
/// </summary>
public interface IInstructionFileReader
{
    Task<InstructionFiles> ReadAsync(IReadOnlyList<string> roots, CancellationToken cancellationToken);

    /// <param name="targetPaths">
    /// The files or directories the run is working on. The instruction files from their root down to
    /// them are read whole, in the same layer as the root ones, so a rule of the subtree applies
    /// beside the rules of the project instead of waiting for the model to search for it.
    /// </param>
    Task<InstructionFiles> ReadAsync(IReadOnlyList<string> roots, IReadOnlyList<string> targetPaths,
        CancellationToken cancellationToken) => ReadAsync(roots, cancellationToken);
}
