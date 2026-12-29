namespace AI.Contracts;

public sealed record BrowserCommand(string Action, double X = 0, double Y = 0, string? Text = null, Guid? Lease = null, Guid? TargetTab = null, string? Reference = null,
    double? EndX = null, double? EndY = null, string? PreviousFrame = null, long AfterSequence = 0, int? SnapshotIndex = null,
    int StartIndex = 0, int MaxLength = 4096, int Limit = 60, bool IncludeImage = false, Guid? ControlId = null);
public sealed record BrowserResult(string? Error = null, string? Data = null, Guid? Lease = null,
    double X = 0, double Y = 0, bool Paused = false, Guid[]? Tabs = null, Guid? ActiveTab = null,
    Dictionary<Guid, string>? Viewports = null, Dictionary<Guid, string>? Origins = null,
    string? FrameId = null, string? LastAction = null, long Sequence = 0, BrowserCapabilities? Capabilities = null,
    Guid? AgentSession = null, BrowserActivity[]? Activity = null, string? InProgress = null, int SnapshotCount = 0, byte[]? Snapshot = null, int? NextIndex = null,
    Dictionary<Guid, string>? Titles = null);

public sealed record BrowserActivity(long Sequence, DateTimeOffset At, bool Agent, string Action, bool Failed, string? Site = null, double? X = null, double? Y = null);

public sealed record BrowserCapabilities(string Engine, bool DomOnly, bool Navigation, bool Viewports,
    bool Evidence, bool Drag, bool Keys, string? DevelopmentOrigin = null);
