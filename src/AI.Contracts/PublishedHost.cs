namespace AI.Contracts;

/// <summary>
/// What the server holding a data directory writes to <see cref="HostProtocol.AddressFileName"/>
/// while it runs: the installed Host on its fixed port, or the Desktop app's embedded server on a
/// port the system chose.
/// </summary>
/// <remarks>
/// The file survives a crash, so it is a hint, never proof: a reader checks that
/// <see cref="Address"/> answers <c>/api/health</c> with <see cref="HostProtocol.ProductName"/>
/// before it relies on it.
/// </remarks>
/// <param name="Address">A loopback address a local client can connect to.</param>
/// <param name="ProcessId">The process that serves it.</param>
/// <param name="ProductName">Always <see cref="HostProtocol.ProductName"/>.</param>
/// <param name="ApiVersion">The <see cref="HostProtocol.ApiVersion"/> the server speaks.</param>
/// <param name="Version">The server's own version.</param>
/// <param name="BuildId">
/// The build the server runs, from <see cref="HostBuildId.Of"/>; null for a server that does not
/// publish one.
/// </param>
public sealed record PublishedHost(Uri Address, int ProcessId, string ProductName, int ApiVersion, string Version,
    string? BuildId = null);
