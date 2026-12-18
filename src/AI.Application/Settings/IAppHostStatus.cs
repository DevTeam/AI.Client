namespace AI.Application.Settings;

using AI.Contracts.Settings;
using AI.Contracts.Updates;

/// <summary>Public runtime metadata for the application tools. Reading it never starts a check or a download.</summary>
public interface IAppHostStatus
{
    AppHostStatusView Read();
}

public sealed record AppHostStatusView(string Product, string Version, string? BuildId, LocalModelStatus LocalModel,
    UpdatePhase UpdatePhase, DateTimeOffset? LastChecked, string? ReleaseVersion, bool UpdatesSupported);
