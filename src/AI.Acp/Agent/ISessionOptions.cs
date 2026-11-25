namespace AI.Acp.Agent;

using System.Text.Json;
using Host;
using Protocol;

/// <summary>
/// A session's settings as ACP shows them: the chat's approval mode as session modes, and the same
/// together with the rest as configuration options, which supersede modes in the protocol.
/// </summary>
public interface ISessionOptions
{
    Task<SessionModeState> ModesAsync(IHostApi api, Guid projectId, Guid chatId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SessionConfigOption>> ConfigOptionsAsync(IHostApi api, Guid projectId, Guid chatId, CancellationToken cancellationToken);

    /// <summary>Changes one option of the chat.</summary>
    /// <exception cref="JsonRpc.JsonRpcException">An unknown option, or a value it does not list.</exception>
    Task SetAsync(IHostApi api, Guid projectId, Guid chatId, string configId, JsonElement value, CancellationToken cancellationToken);
}
