namespace AI.Contracts.Settings;

public sealed record McpBundleInfo(Guid Id, string Name, string Version, string Command, string[] Arguments,
    bool RequiresRoot, string Sha256, int Files, long Bytes);
