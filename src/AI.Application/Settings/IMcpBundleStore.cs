namespace AI.Application.Settings;

using AI.Contracts.Settings;

public interface IMcpBundleStore
{
    Task<IReadOnlyList<McpBundleInfo>> ListAsync(CancellationToken token);
    Task<McpBundleInfo> ImportAsync(byte[] content, string? digest, string? projectRoot, CancellationToken token);
    Task<McpBundleInfo> UpdateAsync(Guid id, string previousDigest, byte[] content, string digest, string? projectRoot, CancellationToken token);
    Task RemoveAsync(Guid id, CancellationToken token);
}
