namespace AI.Infrastructure.Tools;

using Application.Tools;
using Application.Users;
using Contracts.Tools;
using Domain.Users;

public interface IAssistSessionPool
{
    ValueTask InvalidateAsync(ToolRunContext run);
    Task<IToolSession> RentAsync(ToolRunContext run, string grants,
        Func<Task<AssistConnection>> start, CancellationToken cancellationToken);
}

public sealed record AssistConnection(IToolSession Session, Task Completion);

/// <summary>Only an idle process can be reused. A concurrent turn gets a separate workspace.</summary>
public sealed class AssistSessionPool(IUserContext users) : IAssistSessionPool, IAsyncDisposable
{
    private readonly record struct Key(UserId User, Guid Project, Guid Chat, Guid Branch);
    private sealed record Entry(string Grants, AssistConnection Connection, DateTimeOffset Since);
    private readonly Dictionary<Key, Entry> _idle = [];
    private readonly Dictionary<Key, (string Grants, object Epoch, int Active)> _active = [];
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _capacity = new(8);
    private bool _disposed;

    public async ValueTask InvalidateAsync(ToolRunContext run)
    {
        var key = new Key(users.Current, run.ProjectId, run.ChatId, run.BranchId);
        Entry? entry;
        lock (_gate)
        {
            _active.Remove(key);
            _idle.Remove(key, out entry);
        }
        if (entry != null) await entry.Connection.Session.DisposeAsync();
    }

    public async Task<IToolSession> RentAsync(ToolRunContext run, string grants,
        Func<Task<AssistConnection>> start, CancellationToken cancellationToken)
    {
        var key = new Key(users.Current, run.ProjectId, run.ChatId, run.BranchId);
        if (!await _capacity.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("All AI.Assist sessions are busy.");
        object epoch = new();
        try
        {
            Entry? entry;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _idle.Remove(key, out entry);
                if (_active.TryGetValue(key, out var current) && current.Grants == grants)
                {
                    epoch = current.Epoch;
                    _active[key] = (grants, epoch, current.Active + 1);
                }
                else _active[key] = (grants, epoch, 1);
            }

            if (entry != null && (entry.Grants != grants || entry.Connection.Completion.IsCompleted))
            {
                await entry.Connection.Session.DisposeAsync();
                entry = null;
            }

            var connection = entry?.Connection ?? await start();
            return new Lease(connection.Session, () => ReturnAsync(key, grants, epoch, connection));
        }
        catch
        {
            lock (_gate) Finish(key, epoch);
            _capacity.Release();
            throw;
        }
    }

    private bool Finish(Key key, object epoch)
    {
        if (!_active.TryGetValue(key, out var current) || current.Epoch != epoch) return false;
        if (current.Active == 1) _active.Remove(key);
        else _active[key] = (current.Grants, epoch, current.Active - 1);
        return true;
    }

    private async ValueTask ReturnAsync(Key key, string grants, object epoch, AssistConnection connection)
    {
        var entry = new Entry(grants, connection, DateTimeOffset.UtcNow);
        Entry? retired = entry;
        lock (_gate)
        {
            if (Finish(key, epoch) && !_disposed && !connection.Completion.IsCompleted && !_idle.ContainsKey(key))
            {
                retired = null;
                if (_idle.Count >= 4)
                {
                    var oldest = _idle.MinBy(pair => pair.Value.Since);
                    _idle.Remove(oldest.Key);
                    retired = oldest.Value;
                }
                _idle.Add(key, entry);
                _ = ExpireAsync(key, entry.Since, _stop.Token);
            }
        }
        _capacity.Release();
        if (retired != null) await retired.Connection.Session.DisposeAsync();
    }

    private async Task ExpireAsync(Key key, DateTimeOffset since, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(15), token);
            Entry? entry;
            lock (_gate)
            {
                if (!_idle.TryGetValue(key, out entry) || entry.Since != since) return;
                _idle.Remove(key);
            }
            await entry.Connection.Session.DisposeAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        Entry[] idle;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            idle = [.. _idle.Values];
            _idle.Clear();
        }
        await _stop.CancelAsync();
        _stop.Dispose();
        await Task.WhenAll(idle.Select(entry => entry.Connection.Session.DisposeAsync().AsTask()));
    }

    private sealed class Lease(IToolSession session, Func<ValueTask> release) : IToolSession
    {
        private int _returned;
        public IReadOnlyList<AgentTool> Tools => session.Tools;
        public string ValidateArguments(AgentTool tool, string arguments) => session.ValidateArguments(tool, arguments);
        public Task<ToolCallResult> CallAsync(AgentTool tool, string arguments, IProgress<ToolProgress>? progress,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _returned) != 0, this);
            return session.CallAsync(tool, arguments, progress, cancellationToken);
        }
        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _returned, 1) == 0 ? release() : ValueTask.CompletedTask;
    }
}
