namespace AI.Application;

using AI.Contracts;

public interface IBrowserSessions
{
    bool Available { get; }
    void SetHostPorts(IEnumerable<int> ports);
    Task<(bool Used, string? Site)> FinishTurnAsync(Guid project, Guid chat, Guid branch, Guid reply, DateTimeOffset started);
    Task DeleteAsync(Guid project, Guid chat, Guid branch);
    Task<BrowserResult> ExecuteAsync(Guid project, Guid chat, Guid branch, BrowserCommand command,
        bool agent, CancellationToken token);
}
