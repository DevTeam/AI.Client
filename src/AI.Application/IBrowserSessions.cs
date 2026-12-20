namespace AI.Application;

using AI.Contracts;

public interface IBrowserSessions
{
    void SetHostPorts(IEnumerable<int> ports);
    Task DeleteAsync(Guid project, Guid chat, Guid branch);
    Task<BrowserResult> ExecuteAsync(Guid project, Guid chat, Guid branch, BrowserCommand command,
        bool agent, CancellationToken token);
}
