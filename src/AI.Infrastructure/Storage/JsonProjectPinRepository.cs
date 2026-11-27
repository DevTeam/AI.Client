namespace AI.Infrastructure.Storage;

using System.Text.Json;
using AI.Application.Projects;
using AI.Contracts.FileSystem;

/// <summary>
/// Keeps the pinned projects in <c>project-pins.json</c> beside the <c>projects</c> directory, in
/// the order they were pinned. A missing or damaged file reads as nothing pinned.
/// </summary>
public sealed class JsonProjectPinRepository(IFileSystem fileSystem, IUserStorageLocation location)
    : IProjectPinRepository, IDisposable
{
    private readonly AsyncGate _writes = new();

    private string PinsPath => Path.Combine(location.RootDirectory, "project-pins.json");

    public void Dispose() => _writes.Dispose();

    public async Task<IReadOnlyList<Guid>> LoadAsync(CancellationToken cancellationToken)
    {
        var json = await fileSystem.ReadTextAsync(PinsPath, cancellationToken);
        if (json is null) return [];
        try { return JsonSerializer.Deserialize<Guid[]>(json) ?? []; }
        // Only the pins are lost; the projects themselves are untouched.
        catch (JsonException) { return []; }
    }

    public async Task SaveAsync(IReadOnlyList<Guid> projectIds, CancellationToken cancellationToken)
    {
        using var lease = await _writes.EnterAsync(cancellationToken);
        await fileSystem.WriteTextAsync(PinsPath + ".tmp", JsonSerializer.Serialize(projectIds.Distinct()), cancellationToken);
        await fileSystem.MoveAsync(PinsPath + ".tmp", PinsPath, true, cancellationToken);
    }
}
