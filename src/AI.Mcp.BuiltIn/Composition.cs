// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Mcp.BuiltIn;

using System.Diagnostics;
using AI.FileSystem;
using AI.Search;
using Archives;
using Files;
using Grants;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using AI.Sandbox;
using Process;
using Sandbox;
using Scripts;
using Triggers;
using Pure.DI;
using Web;

internal sealed partial class Composition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup()
            .Hint(Hint.Comments, "Off")
            .Hint(Hint.Resolve, "Off")
            .Hint(Hint.ThreadSafe, "Off")
            .Root<Program>(nameof(Root))
            .Root<ScriptRunner>(nameof(Worker))
            // File system: the platform is one implementation of the contract, a fake in tests is another.
            // The spare script worker is state the whole session shares.
            .Singleton<SystemFileSystem, SystemPath, ScriptWorkers, ProcessSessions>()
            // Tools
            // Bound to their one contract: registered as a whole they would also expose their shared base.
            .Bind<IToolFactory>(Tag.Unique).To<ProcessRunTool>()
            .Bind<IToolFactory>(Tag.Unique).To<ProcessRunSandboxedTool>()
            .Transient<ProcessWaitTool, ProcessStopTool, ScriptRunTool, TriggerWaitTool, FetchTool, ListAllowedDirectoriesTool, ReadTextFileTool, ReadMultipleFilesTool, ReadImageFileTool,
                ListDirectoryTool, DirectoryTreeTool,
                SearchFilesTool, GrepFilesTool, GetFileInfoTool, WriteFileTool, EditFileTool, CreateDirectoryTool, MoveFileTool,
                DeleteFileTool, DeleteDirectoryTool, McpBundleTool, ZipListTool, ZipReadTool, ZipExtractTool, ZipCreateTool>(Tag.Unique)
            .Transient<AI.Bundles.McpBundleReader>()
            .Singleton(_ => new AI.Bundles.BundleSource(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }))
            .Transient<ProcessRunner, ProcessScriptRunner, ProcessLauncher, ToolSandbox, TriggerWaiter, EnvironmentGrantSource, PathGuard, HtmlText, BuiltInToolReply>()
            // The engine comes from the library's own root: a search keeps no state between requests, and
            // that root is the one way to obtain it without linking the library's internal setup.
            .Bind<ISearchEngine>().To(_ => new SearchComposition().Engine)
            .Transient(_ => new WebFetcher(WebFetcher.CreateDefaultHandler()))
            // The readiness probe is its own handler, not a second setting of fetch's: a handler that
            // followed redirects would let a loopback condition reach the public host it was refused
            // for. Shared, because a handler per wait would be a socket pool per call.
            .Singleton(_ => new HttpProbe())
            .Transient((IEnumerable<IToolFactory> toolFactories) =>
            {
                var tools = new McpServerPrimitiveCollection<McpServerTool>();
                foreach (var toolFactory in toolFactories)
                {
                    tools.Add(toolFactory.Create());
                }

                return tools;
            })
            .Transient((McpServerPrimitiveCollection<McpServerTool> tools) => McpServer.Create(
                new StdioServerTransport("Built‑in"),
                new McpServerOptions
                {
                    ServerInfo = new Implementation { Name = "Built‑in", Version = "1.0.0" },
                    ToolCollection = tools
                }));
}
