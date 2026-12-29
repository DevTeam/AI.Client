namespace AI;

using AI.Application.Settings;
using AI.Contracts.Settings;
using AI.FileSystem;
using AI.Infrastructure.Settings;
using Microsoft.Extensions.Logging.Abstractions;

internal static class ComponentFixture
{
    public static IMcpComponentCatalog Create()
    {
        var files = new SystemFileSystem();
        var paths = new SystemPath();
        var validator = new McpComponentValidator(paths);
        return new McpComponentCatalog(files, paths, new McpComponentManifestReader(files, paths, validator),
            validator, new ComponentSkillCatalog(files, paths), NullLogger<McpComponentCatalog>.Instance);
    }

    public static async Task<InstalledMcpComponent?> AssistAsync() =>
        (await Create().GetAsync(CancellationToken.None)).GetValueOrDefault(McpComponents.Assist.Id);
}
