namespace AI.Acp.Agent;

/// <summary>An ACP session: one chat of one project, its main branch, one prompt at a time.</summary>
internal sealed class AcpSession(Guid projectId, Guid chatId)
{
    private int _busy;
    private volatile bool _cancelRequested;

    public string Id => ChatId.ToString();

    public Guid ProjectId { get; } = projectId;

    public Guid ChatId { get; } = chatId;

    public bool CancelRequested => _cancelRequested;

    public bool TryBegin()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        _cancelRequested = false;
        return true;
    }

    public void End() => Volatile.Write(ref _busy, 0);

    /// <summary>Marks the turn in flight as cancelled; false when there is none.</summary>
    public bool RequestCancel()
    {
        if (Volatile.Read(ref _busy) == 0) return false;
        _cancelRequested = true;
        return true;
    }
}
