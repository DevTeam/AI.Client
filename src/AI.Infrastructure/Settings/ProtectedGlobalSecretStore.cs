namespace AI.Infrastructure.Settings;

using AI.Application.Settings;
using AI.Contracts.FileSystem;
using Credentials;
using Storage;
using System.Text;

public sealed class ProtectedGlobalSecretStore(
    IFileSystem fileSystem,
    IGlobalSettingsPaths paths,
    IUserDataProtector protector) : IGlobalSecretStore
{
    public async Task<string?> GetAsync(string scope, Guid id, CancellationToken cancellationToken)
    {
        var path = paths.GetSecretPath(scope, id);
        // Asking whether the secret was ever saved before reading it is not a shortcut: a read of an
        // absent document is what the storage layer retries, so a caller that asks for a secret that
        // most configurations do not have — the environment of each stdio MCP server, say — paid that
        // retry for nothing, several times per turn.
        if (!await fileSystem.FileExistsAsync(path, cancellationToken)) return null;
        var value = await fileSystem.ReadTextAsync(path, cancellationToken);
        return value is null ? null : Encoding.UTF8.GetString(protector.Unprotect(Convert.FromBase64String(value)));
    }

    public async Task SetAsync(string scope, Guid id, string? value, CancellationToken cancellationToken)
    {
        var path = paths.GetSecretPath(scope, id);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (await fileSystem.FileExistsAsync(path, cancellationToken)) await fileSystem.DeleteFileAsync(path, cancellationToken);
            return;
        }

        var protectedValue = protector.Protect(Encoding.UTF8.GetBytes(value.Trim()));
        await fileSystem.WriteTextAsync(path, Convert.ToBase64String(protectedValue), cancellationToken);
    }

    public Task<bool> ExistsAsync(string scope, Guid id, CancellationToken cancellationToken) =>
        fileSystem.FileExistsAsync(paths.GetSecretPath(scope, id), cancellationToken);
}
