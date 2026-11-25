namespace AI.Acp.Host;

public sealed class HostApiFactory : IHostApiFactory
{
    // Without a timeout: the run events stream stays open for as long as a turn lasts.
    public IHostApi Create(Uri address) =>
        new HostApi(new HttpClient { BaseAddress = address, Timeout = Timeout.InfiniteTimeSpan });
}
