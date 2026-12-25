namespace AI.Application.Tests.Tools;

using AI.Contracts.Tools;
using Shouldly;
using Xunit;

public class BuiltInToolPresentationTests
{
    // The adapter set, codec and fallback the containers really produce.
    private readonly ToolsComposition _tools = new();

    private ToolCallPresentation Call(string name, string arguments) =>
        _tools.Presentations.DescribeCall("mcp_built_in__" + name, arguments);

    private ToolResultPresentation Result(string name, string arguments, string structured) =>
        _tools.Presentations.DescribeResult("mcp_built_in__" + name, arguments,
            _tools.Codec.Read($$"""{"structuredContent":{{structured}}}"""));

    [Fact]
    public void AssistShowsStaleDiagnosticsAndPreviewDiff()
    {
        Call("session_load", "{}").Safety.ShouldBe(ToolSafety.Destructive);
        Result("diagnostics", "{}", """{"stale":true,"errors":0}""").Severity.ShouldBe(ToolResultSeverity.Warning);
        var preview = Result("rename_preview", "{}", """
            {"edits":[{"file":"Test.cs","span":"1:1-1:4","before":"Foo","after":"Bar"}]}
            """);
        preview.BodyFormat.ShouldBe(ToolBodyFormat.Diff);
        preview.Body.ShouldNotBeNull().ShouldContain("-Foo");
        preview.Body.ShouldContain("+Bar");
    }

    [Fact]
    public void ShouldNameFileCallsAfterWhatTheyDoToWhichFile()
    {
        Call("read_text_file", """{"path":"C:\\src\\web\\MessageFeed.razor"}""").Title.ShouldBe("Read file");
        // Only the tail of the path: every row in one directory shares the prefix.
        Call("read_text_file", """{"path":"C:\\src\\web\\MessageFeed.razor"}""").Detail.ShouldBe("web/MessageFeed.razor");
        Call("edit_file", """{"path":"/a/b/c.cs"}""").Title.ShouldBe("Edit file");
        Call("search_files", """{"path":"/src","pattern":"*.razor"}""").Detail.ShouldBe("*.razor");
        // A content search is named after what is being looked for, not where.
        Call("grep_files", """{"path":"/src","query":"IToolSession"}""").Title.ShouldBe("Search in files");
        Call("grep_files", """{"path":"/src","query":"IToolSession"}""").Detail.ShouldBe("IToolSession");
    }

    [Fact]
    public void ShouldCountFilesRatherThanNamingThemForABatchRead()
    {
        Call("read_multiple_files", """{"paths":["a.cs","b.cs"]}""").Detail.ShouldBe("2 files");
        Call("read_multiple_files", """{"paths":["a.cs"]}""").Detail.ShouldBe("1 file");
    }

    [Fact]
    public void ShouldDescribeAnImageReadByThePictureItReturned()
    {
        var call = Call("read_image_file", """{"path":"C:\\src\\assets\\logo.png"}""");
        call.Title.ShouldBe("Read image");
        call.Detail.ShouldBe("assets/logo.png");
        call.Safety.ShouldBe(ToolSafety.ReadOnly);

        var described = Result("read_image_file", "{}",
            """{"path":"/a.png","mediaType":"image/png","bytes":2048,"width":640,"height":480,"attached":true}""");
        described.Summary.ShouldBe("Image attached");
        described.Severity.ShouldBe(ToolResultSeverity.Ok);
        described.Facts.ShouldContain(fact => fact.Label == "Dimensions" && fact.Value == "640×480");
        described.Facts.ShouldContain(fact => fact.Label == "Media type" && fact.Value == "image/png");

        // A result whose bytes did not travel is worth a warning: the model was told about an image
        // it cannot see.
        Result("read_image_file", "{}",
                """{"path":"/a.png","mediaType":"image/png","bytes":2048,"attached":false}""")
            .Summary.ShouldBe("Image not attached");
    }

    [Fact]
    public void ShouldMarkWritingToolsDestructiveAndReadingToolsReadOnly()
    {
        Call("read_text_file", """{"path":"/a"}""").Safety.ShouldBe(ToolSafety.ReadOnly);
        Call("edit_file", """{"path":"/a"}""").Safety.ShouldBe(ToolSafety.Destructive);
        Call("write_file", """{"path":"/a"}""").Safety.ShouldBe(ToolSafety.Destructive);
        Call("create_directory", """{"path":"/a"}""").Safety.ShouldBe(ToolSafety.Mutating);
        Call("delete_file", """{"path":"/a"}""").Safety.ShouldBe(ToolSafety.Destructive);
        Call("delete_directory", """{"path":"/a"}""").Safety.ShouldBe(ToolSafety.Destructive);
    }

    [Fact]
    public void ShouldSayWhenADirectoryDeleteTakesTheWholeSubtreeWithIt()
    {
        // The destructive flag is on the tool either way; the row should tell the two calls apart.
        Call("delete_directory", """{"path":"/src/gen","recursive":true}""").Title.ShouldBe("Delete directory (recursive)");
        Call("delete_directory", """{"path":"/src/gen","recursive":false}""").Title.ShouldBe("Delete directory");
        Call("delete_directory", """{"path":"/src/gen"}""").Title.ShouldBe("Delete directory");
        Call("delete_directory", """{"path":"/src/gen"}""").Detail.ShouldBe("src/gen");
    }

    [Fact]
    public void ShouldNotCallADryRunEditDestructive()
    {
        // The server declares the tool destructive; this invocation asked it not to write.
        Call("edit_file", """{"path":"/a","dryRun":true}""").Safety.ShouldBe(ToolSafety.ReadOnly);
    }

    [Fact]
    public void ShouldSummarizeResultsFromWhatTheToolActuallyReported()
    {
        Result("read_text_file", "{}", """{"path":"/a.cs","lineCount":42,"truncated":false}""")
            .Summary.ShouldBe("42 lines");
        Result("search_files", "{}", """{"path":"/src","matches":["a","b","c"],"truncated":false}""")
            .Summary.ShouldBe("3 matches");
        Result("list_directory", "{}", """{"path":"/src","entries":[],"truncated":false}""")
            .Summary.ShouldBe("0 entries");
        // Matching lines are the answer; the file count is how widely they are spread.
        Result("grep_files", "{}",
                """{"path":"/src","query":"x","files":[{"path":"/src/a.cs"}],"totalMatches":7,"filesScanned":3,"filesSkipped":0,"truncated":false}""")
            .Summary.ShouldBe("7 matches in 1 file");
        Result("edit_file", "{}", """{"path":"/a.cs","applied":2,"diff":"-x\n+y","dryRun":false}""")
            .Summary.ShouldBe("2 edits");
        Result("create_directory", "{}", """{"path":"/a","created":false}""")
            .Summary.ShouldBe("Already existed");
        // A byte count below 1 KB keeps this assertion independent of the machine's culture.
        Result("delete_file", "{}", """{"path":"/a.cs","deleted":true,"bytes":512}""")
            .Summary.ShouldBe("Deleted · 512 B");
        Result("delete_directory", "{}", """{"path":"/src","deleted":true,"recursive":false}""")
            .Summary.ShouldBe("Deleted");
        Result("delete_directory", "{}", """{"path":"/src","deleted":true,"recursive":true}""")
            .Summary.ShouldBe("Deleted, recursive");
    }

    [Fact]
    public void ShouldSurfaceTruncationAsAWarningWithoutCallingItAFailure()
    {
        var described = Result("list_directory", "{}", """{"path":"/src","entries":[1,2],"truncated":true}""");

        described.Severity.ShouldBe(ToolResultSeverity.Warning);
        described.Summary.ShouldBe("2 entries, truncated");
    }

    [Fact]
    public void ShouldOfferAnEditDiffAsADiffBody()
    {
        var described = Result("edit_file", "{}", """{"path":"/a.cs","applied":1,"diff":"-alpha\n+beta","dryRun":false}""");

        described.BodyFormat.ShouldBe(ToolBodyFormat.Diff);
        described.Body.ShouldBe("-alpha\n+beta");
    }

    [Fact]
    public void ShouldReportABuiltInToolsOwnErrorFieldAsTheFailure()
    {
        // Built-in tools report the reason in the result, not only through isError.
        var described = Result("read_text_file", "{}", """{"path":"/x","error":"No directory grant covers this path."}""");

        described.Severity.ShouldBe(ToolResultSeverity.Error);
        described.Summary.ShouldBe("No directory grant covers this path.");
    }

    [Theory]
    [InlineData("process_run", "Run process")]
    [InlineData("process_run_sandboxed", "Run process in sandbox")]
    public void ShouldShowTheCommandForAProcessRun(string tool, string title)
    {
        var call = Call(tool, """{"executable":"dotnet","arguments":["build","--no-restore"]}""");

        call.Title.ShouldBe(title);
        call.Detail.ShouldBe("dotnet build --no-restore");
        call.Safety.ShouldBe(ToolSafety.Destructive);
    }

    [Fact]
    public void ShouldTreatANonZeroExitAsAWarningRatherThanAnError()
    {
        // The call did what it was asked; the command failed. That is a real outcome the model
        // will act on, not a host failure.
        var described = Result("process_run", "{}",
            """{"exitCode":1,"stdout":"","stderr":"boom","durationMs":12,"timedOut":false,"truncated":false}""");

        described.Severity.ShouldBe(ToolResultSeverity.Warning);
        described.Summary.ShouldBe("Exit 1");
        described.Facts.ShouldContain(fact => fact.Label == "Exit code" && fact.Value == "1");
        described.Body.ShouldNotBeNull();
        described.Body!.ShouldContain("stderr:");
    }

    [Fact]
    public void ShouldSayTimedOutWhenThatIsWhatHappened()
    {
        Result("process_run", "{}",
                """{"exitCode":null,"stdout":"","stderr":"","durationMs":600,"timedOut":true,"truncated":false}""")
            .Summary.ShouldBe("Timed out · verification incomplete");
    }

    [Theory]
    [InlineData("process_run")]
    [InlineData("process_run_sandboxed")]
    [InlineData("process_wait")]
    public void ShouldShowRunningWithoutClaimingCompletionOrFailure(string tool)
    {
        var described = Result(tool, "{}",
            """{"status":"running","processId":"session-handle","exitCode":null,"stdout":"working","stderr":"","durationMs":10,"timedOut":false,"truncated":false,"stdoutPath":"/tmp/stdout.log"}""");
        described.Summary.ShouldBe("Running");
        described.Severity.ShouldBe(ToolResultSeverity.Ok);
        described.Facts.ShouldContain(fact => fact.Label == "Process" && fact.Value == "session-handle");
        described.Facts.ShouldContain(fact => fact.Label == "Stdout log" && fact.Value == "/tmp/stdout.log");
    }

    [Fact]
    public void ShouldShowAStoppedProcessAsIncompleteVerification()
    {
        var described = Result("process_stop", "{}",
            """{"status":"stopped","exitCode":null,"stdout":"partial","stderr":"","durationMs":10,"timedOut":false,"truncated":false,"error":"Process stopped before completion; partial effects may have occurred."}""");
        described.Summary.ShouldBe("Stopped · verification incomplete");
        described.Severity.ShouldBe(ToolResultSeverity.Warning);
        Call("process_wait", """{"processId":"owned"}""").Title.ShouldBe("Wait for command");
        Call("process_stop", """{"processId":"owned"}""").Detail.ShouldBe("owned");
    }

    [Fact]
    public void ShouldShowTheHostForAFetchAndItsStatusForTheResult()
    {
        Call("fetch", """{"url":"https://example.com/a/b?c=d"}""").Detail.ShouldBe("example.com");

        var described = Result("fetch", "{}",
            """{"url":"https://example.com","status":404,"contentType":"text/html","content":"…","truncated":false}""");
        described.Summary.ShouldBe("HTTP 404");
        described.Severity.ShouldBe(ToolResultSeverity.Warning);
    }

    [Theory]
    [InlineData("read_text_file")]
    [InlineData("edit_file")]
    [InlineData("process_run")]
    [InlineData("fetch")]
    public void ShouldSurviveAResultThatDoesNotMatchTheExpectedShape(string name)
    {
        // Structured content is validated against the output schema on the way in, but a chat file
        // can be hand-edited and a schema can change between builds.
        var described = _tools.Presentations.DescribeResult(
            "mcp_built_in__" + name, "{}",
            _tools.Codec.Read("""{"structuredContent":{"unexpected":[1,2]}}"""));

        described.ShouldNotBeNull();
        described.Summary.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ShouldLeaveToolsFromOtherServersToTheGenericAdapter()
    {
        // A third-party server may well have a tool called edit_file; its result shape is its own.
        _tools.Presentations.DescribeCall("mcp_other__edit_file", """{"path":"/a"}""")
            .Title.ShouldBe("Edit file");
        _tools.Presentations.DescribeCall("mcp_other__edit_file", """{"path":"/a"}""")
            .Safety.ShouldBe(ToolSafety.Unknown);
    }
}
