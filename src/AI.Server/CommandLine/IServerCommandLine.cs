namespace AI.Server.CommandLine;

using System.CommandLine;
using Hosting;

/// <summary>
/// The options every executable that hosts the server accepts, so that <c>--data-dir</c> means the
/// same thing for the standalone host and the desktop app.
/// </summary>
public interface IServerCommandLine
{
    void AddTo(Command command);

    ServerOptions Bind(ParseResult result, string? urls, bool serveWeb);

    /// <summary>Adds only <c>--data-dir</c>, for a subcommand that works on a data directory without serving it.</summary>
    void AddDataDirectoryTo(Command command);

    /// <summary>
    /// The full path of the data directory the command line names. Read it through the instance that
    /// added the option: each instance has options of its own.
    /// </summary>
    string DataDirectory(ParseResult result);
}
