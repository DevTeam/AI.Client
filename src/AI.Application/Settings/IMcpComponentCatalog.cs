namespace AI.Application.Settings;

using AI.Contracts.Settings;
using AI.Contracts.Skills;

public sealed record InstalledMcpComponent(McpComponent Registration, string Executable,
    McpComponentManifest? Manifest, IReadOnlyList<SkillDefinition> Skills, McpServerSettings? Launch);

public interface IMcpComponentCatalog
{
    Task<IReadOnlyDictionary<Guid, InstalledMcpComponent>> GetAsync(CancellationToken token);
}

public interface IMcpComponentManifestReader
{
    Task<McpComponentManifest?> ReadAsync(McpComponent component, string directory, CancellationToken token);
}

public interface IMcpComponentValidator
{
    bool Matches(McpComponent registration, McpComponentManifest manifest);
    McpServerSettings? Launch(McpComponent registration, string executable);
}

public interface IComponentSkillCatalog
{
    Task<IReadOnlyList<SkillDefinition>> ReadAsync(McpComponentManifest manifest, string directory, CancellationToken token);
}
