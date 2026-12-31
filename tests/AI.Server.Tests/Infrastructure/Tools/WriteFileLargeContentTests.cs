namespace AI.Infrastructure.Tests.Tools;

using AI.FileSystem;
using AI.Mcp.BuiltIn;
using AI.Mcp.BuiltIn.Files;
using AI.Mcp.BuiltIn.Grants;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;
using Shouldly;
using System.Text;
using Xunit;

/// <summary>
/// WriteFileTool through its MCP tool object (the same one the protocol handler resolves by name):
/// large content, every character class, and a byte-for-byte comparison with the file on disk.
/// A write that loses bytes must fail, never report success.
/// </summary>
public sealed class WriteFileLargeContentTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("ai-write-file-test-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary directory is not a test failure.
        }

        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(15 * 1024, "\n")]
    [InlineData(20 * 1024, "\n")]
    [InlineData(30 * 1024, "\r\n")]
    [InlineData(50 * 1024, "\n")]
    public async Task WritesLargeContentByteForByte(int targetBytes, string lineEnding)
    {
        var content = Content(targetBytes, lineEnding);
        var path = Path.Combine(_root, $"file-{targetBytes}.txt");

        var result = await CallAsync("write_file", new { path, content });

        result.IsError.ShouldBe(false);
        var bytes = await File.ReadAllBytesAsync(path, Token);
        bytes.ShouldBe(Encoding.UTF8.GetBytes(content));
        result.StructuredContent!.Value.GetProperty("bytes").GetInt64()
            .ShouldBe(Encoding.UTF8.GetByteCount(content));
    }

    [Fact]
    public async Task ReportsErrorWhenTheWrittenFileIsShorterThanReceivedContent()
    {
        var path = Path.Combine(_root, "short.txt");
        var content = Content(20 * 1024, "\n");
        // A file system whose write keeps only the first half of the content it was given: the
        // tool must report an error instead of a successful bytes count.
        var real = new SystemFileSystem();
        var files = new Mock<IFileSystem>();
        files.Setup(f => f.DirectoryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        files.Setup(f => f.FileExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        files.Setup(f => f.WriteTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, string text, CancellationToken token) => real.WriteTextAsync(path, text[..(text.Length / 2)], token));
        files.Setup(f => f.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, CancellationToken token) => real.OpenReadAsync(path, token));

        var result = await CallAsync("write_file", new { path, content }, files.Object);

        result.IsError.ShouldBe(true);
        result.StructuredContent!.Value.GetProperty("error").GetString()!.ShouldContain("Write verification failed");
    }

    [Fact]
    public async Task ReportsErrorWhenTheWrittenFileCannotBeReadBack()
    {
        var path = Path.Combine(_root, "unreadable.txt");
        var content = Content(20 * 1024, "\n");
        // A file system whose read-back returns null (the path disappeared or is held open after
        // the write): the message must say so plainly rather than print "wrote -1 of N bytes".
        var files = new Mock<IFileSystem>();
        files.Setup(f => f.DirectoryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        files.Setup(f => f.FileExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        files.Setup(f => f.WriteTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        files.Setup(f => f.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((Stream?)null);

        var result = await CallAsync("write_file", new { path, content }, files.Object);

        result.IsError.ShouldBe(true);
        var error = result.StructuredContent!.Value.GetProperty("error").GetString()!;
        error.ShouldContain("could not be read back");
        error.ShouldNotContain("-1");
        result.StructuredContent.Value.GetProperty("bytes").GetInt64().ShouldBe(0);
    }

    private async Task<CallToolResult> CallAsync(string name, object arguments, IFileSystem? files = null)
    {
        var tool = new WriteFileTool(
            new PathGuard(new Grants(new DirectoryGrantSpec(_root, true,
                new HashSet<GrantCapability> { GrantCapability.Write, GrantCapability.Read, GrantCapability.Edit }))),
            new BuiltInToolReply(), files ?? new SystemFileSystem()).Create();
        tool.ProtocolTool.Name.ShouldBe(name);
        var json = System.Text.Json.JsonSerializer.Serialize(arguments);
        var dictionary = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(json)!;
        var request = new JsonRpcRequest { Method = "tools/call", Params = System.Text.Json.Nodes.JsonNode.Parse(json) };
        return await tool.InvokeAsync(new RequestContext<CallToolRequestParams>(
            new Mock<McpServer>().Object, request, new CallToolRequestParams { Name = name, Arguments = dictionary }), Token);
    }

    private static string Content(int targetBytes, string lineEnding)
    {
        var builder = new StringBuilder(targetBytes + 256);
        var index = 0;
        while (builder.Length < targetBytes)
        {
            // Cyrillic, both quote kinds, backslashes and Windows paths: everything that JSON
            // escaping multiplies, so a size limit met in escaped form would show up here.
            builder.Append("строка ").Append(index++)
                .Append(": \"кавычки\" и \\слэши\\ и \\\\двойные\\\\ C:\\DOS\\LINZA.ASM; ")
                .Append("tab\tend").Append(lineEnding);
        }
        return builder.ToString();
    }

    private sealed class Grants(params DirectoryGrantSpec[] grants) : IGrantSource
    {
        public IReadOnlyList<DirectoryGrantSpec> Load() => grants;
    }
}
