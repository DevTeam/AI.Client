namespace AI.Application.Tools;

/// <summary>
/// How long a call may stay silent. The policy timeout used to measure the call's whole
/// duration, which cannot be set correctly for both audiences: the same number has to fit a
/// file read and a fan-out of subtasks, and the fan-out lost — it was killed mid-flight with
/// every subtask it had started thrown away, while its progress notifications said plainly that
/// it was working. MCP allows resetting the timeout on progress for exactly this reason, so the
/// number now means what it can mean for both: how long a tool may say nothing at all.
/// </summary>
internal sealed class ToolCallPatience
{
    /// <summary>
    /// The longest any one call may run, however talkative it is. A tool that keeps reporting keeps
    /// its patience renewed, so without this a wedged loop that says so every second would never end.
    /// </summary>
    private static readonly TimeSpan MaxCallDuration = TimeSpan.FromHours(24);

    private readonly CancellationTokenSource _source;
    private readonly TimeSpan _silence;
    private readonly long _expires;

    public ToolCallPatience(CancellationTokenSource source, TimeSpan silence)
    {
        _source = source;
        _silence = silence;
        _expires = Environment.TickCount64 + (long)MaxCallDuration.TotalMilliseconds;
        Renew();
    }

    public void Renew()
    {
        var left = TimeSpan.FromMilliseconds(Math.Max(0, _expires - Environment.TickCount64));
        try
        {
            _source.CancelAfter(_silence < left ? _silence : left);
        }
        catch (ObjectDisposedException)
        {
            // Progress is forwarded fire-and-forget, so a last notification can arrive after the
            // call it belongs to has finished and disposed its source. There is nothing left to
            // extend, which is the answer rather than a problem.
        }
    }
}
