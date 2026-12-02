namespace AI.Application.Runs;

using Contracts.Chats;
using Domain.Runs;

public interface IChatRunRecovery
{
    /// <summary>Prepares saved runs and yields each with its chat while the chat lease is held.</summary>
    IAsyncEnumerable<(ChatRunState State, ChatDetails Chat)> RecoverAsync(CancellationToken cancellationToken);
}
