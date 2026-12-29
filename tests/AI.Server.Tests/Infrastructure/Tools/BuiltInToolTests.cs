using AI.Mcp.BuiltIn;
using AI.Mcp.BuiltIn.Grants;
using AI.Mcp.BuiltIn.Process;
using AI.Mcp.BuiltIn.Web;

namespace AI.Infrastructure.Tests.Tools;

using AI.Application.Settings;
using AI.Application.Schemas;
using AI.Application.Tools;
using AI.FileSystem;
using AI.Sandbox;
using AI.Contracts.Settings;
using AI.Contracts.Tools;
using AI.Infrastructure.Tools;
using Moq;
using Shouldly;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

[Trait("Category", "Integration")]
public sealed class BuiltInToolTests
{
    [Fact]
    public async Task ShouldKillDescendantsWhenTheirParentExits()
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", "$child = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile -NonInteractive -Command Start-Sleep -Seconds 30'; $child.Id"],
            // Generous: two cold PowerShell starts on a fresh CI runner can take well over ten seconds.
            AppContext.BaseDirectory, 120000), CancellationToken.None);
        result.ExitCode.ShouldBe(0, result.ToString());
        var pid = int.Parse(result.Stdout.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        System.Diagnostics.Process child;
        try { child = System.Diagnostics.Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (child)
        {
            try { await child.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); }
            finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        }
    }

    [Fact]
    public async Task ShouldNotInheritArbitraryHostEnvironment()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string variable = "AI_CLIENT_PROCESS_TEST_SECRET";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "test-value");
        try
        {
            var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-Command", "[Console]::Write([Environment]::GetEnvironmentVariable('AI_CLIENT_PROCESS_TEST_SECRET'))"],
                AppContext.BaseDirectory), CancellationToken.None);
            result.ExitCode.ShouldBe(0);
            result.Stdout.ShouldBeEmpty();
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }
    [Fact]
    public async Task ShouldDecodeOutputAsUtf8OrInTheOemCodePage()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string text = "привет, мир";
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var oem = System.Text.Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        // The text must survive the OEM page for that half of the check to mean anything.
        var encodings = oem.GetString(oem.GetBytes(text)) == text ? [System.Text.Encoding.UTF8, oem] : new[] { System.Text.Encoding.UTF8 };
        foreach (var encoding in encodings)
        {
            var bytes = string.Join(",", encoding.GetBytes(text));
            var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-Command", $"$b=[byte[]]@({bytes}); $o=[Console]::OpenStandardOutput(); $o.Write($b,0,$b.Length); $o.Flush()"],
                AppContext.BaseDirectory, 10000), TestContext.Current.CancellationToken);
            result.ExitCode.ShouldBe(0, result.Stderr);
            result.Stdout.ShouldBe(text, encoding.WebName);
        }
    }

    [Fact]
    public async Task ShouldDiscoverValidateAndRunOverStdio()
    {
        // The call below lets the tool wait 60 s for `dotnet --info`, and opening the built-in server
        // adds a cold start on a fresh runner. A test budget below that only ever reports its own
        // cancellation: on windows-latest it expired at 30 s inside the call, not in the assertion.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        await using var session = await CreateFactory().OpenAsync([], ToolRunContext.None, timeout.Token);
        session.Tools.Select(item => item.OriginalName).ShouldBe(
        [
            "process_run", "process_run_sandboxed", "process_wait", "process_stop", "trigger_wait", "fetch", "list_allowed_directories", "read_text_file", "read_multiple_files", "read_image_file", "list_directory",
            "directory_tree", "search_files", "grep_files", "get_file_info", "write_file", "edit_file", "create_directory",
            "move_file", "delete_file", "delete_directory", "mcp_bundle", "zip_list", "zip_read", "zip_extract", "zip_create", "cs_run"
        ], ignoreOrder: true);
        var tool = session.Tools.Single(item => item.OriginalName == "process_run");
        tool.SchemaHash.Length.ShouldBe(64);
        var timeoutSchema = tool.ModelDefinition.InputSchema.GetProperty("properties").GetProperty("timeoutMs");
        timeoutSchema.GetProperty("default").GetInt32().ShouldBe(600000);
        timeoutSchema.GetProperty("maximum").GetInt32().ShouldBe(86400000);
        var properties = tool.ModelDefinition.InputSchema.GetProperty("properties");
        properties.GetProperty("memoryLimitMb").GetProperty("minimum").GetInt32().ShouldBe(ChildProcessLimits.MinimumMemoryMb);
        properties.GetProperty("processLimit").GetProperty("maximum").GetInt32().ShouldBe(ChildProcessLimits.MaximumProcesses);
        tool.ModelDefinition.Description.ShouldContain($"default {ChildProcessLimits.DefaultMemoryMb}");
        var arguments = JsonSerializer.Serialize(new { executable = "dotnet", arguments = (string[])["--info"], workingDirectory = AppContext.BaseDirectory, timeoutMs = 86400000, waitTimeoutMs = 60000 });
        session.ValidateArguments(tool, arguments).ShouldNotBeNullOrWhiteSpace();
        // A number past its bound is brought back to it rather than refused: the bound is what the
        // tool would have applied anyway, and a refusal costs the model a whole step.
        using (var clamped = JsonDocument.Parse(session.ValidateArguments(tool,
                   JsonSerializer.Serialize(new { executable = "dotnet", timeoutMs = 86400001, memoryLimitMb = 1 }))))
        {
            clamped.RootElement.GetProperty("timeoutMs").GetInt64().ShouldBe(86400000);
            clamped.RootElement.GetProperty("memoryLimitMb").GetInt64().ShouldBe(ChildProcessLimits.MinimumMemoryMb);
        }
        // The session grants no directory, so the sandboxed runner may not enter BaseDirectory: the run
        // goes through the unrestricted runner, which takes the same arguments.
        var sandboxed = session.Tools.Single(item => item.OriginalName == "process_run_sandboxed");
        sandboxed.ModelDefinition.InputSchema.GetRawText().ShouldBe(tool.ModelDefinition.InputSchema.GetRawText());
        var result = await session.CallAsync(tool, arguments, null, timeout.Token);
        // A non-zero run reports through the result, so say what it was rather than only that it failed.
        result.IsError.ShouldBeFalse(result.ModelContent);
        result.StructuredContent.ShouldNotBeNull();
        result.StructuredContent!.Value.GetProperty("exitCode").GetInt32().ShouldBe(0);
        result.StructuredContent!.Value.GetProperty("stdout").GetString().ShouldNotBeNullOrWhiteSpace();
        var trigger = await Structured(session, "trigger_wait", new
        {
            conditions = new[] { new { type = "delay", afterMs = 10 } }, timeoutMs = 1000
        }, timeout.Token);
        trigger.GetProperty("outcome").GetString().ShouldBe("triggered");
        trigger.GetProperty("conditionIndex").GetInt32().ShouldBe(0);
        // A timeout says what the wait actually had and what every condition last saw, so an empty
        // result can no longer be mistaken for a condition that was never read.
        trigger.GetProperty("timeoutMs").GetInt32().ShouldBe(1000);
        trigger.GetProperty("observed").GetArrayLength().ShouldBe(1);
        var expired = await Structured(session, "trigger_wait", new
        {
            conditions = new[] { new { type = "delay", afterMs = 5000 } }, timeoutMs = 10
        }, timeout.Token);
        expired.GetProperty("outcome").GetString().ShouldBe("timeout");
        expired.GetProperty("timeoutMs").GetInt32().ShouldBe(10);
        expired.GetProperty("observed").GetArrayLength().ShouldBe(1);
        var completion = await Structured(session, "trigger_wait", new
        {
            conditions = new[] { new { type = "process_completed",
                processSessionId = result.StructuredContent.Value.GetProperty("processId").GetString() } },
            timeoutMs = 60000
        }, timeout.Token);
        completion.GetProperty("outcome").GetString().ShouldBe("triggered");
        completion.GetProperty("processResult").GetProperty("status").GetString().ShouldBe("completed");
        completion.GetProperty("processResult").GetProperty("exitCode").GetInt32().ShouldBe(0);
        session.Tools.Single(item => item.OriginalName == "trigger_wait").ModelDefinition.InputSchema
            .GetProperty("properties").GetProperty("timeoutMs").GetProperty("maximum").GetInt32().ShouldBe(86400000);
        // A condition list is bounded by the tool, not only by the waiter: an over-long list is
        // refused before a single watcher is created.
        session.Tools.Single(item => item.OriginalName == "trigger_wait").ModelDefinition.InputSchema
            .GetProperty("properties").GetProperty("conditions").GetProperty("maxItems").GetInt32().ShouldBe(8);
        session.Tools.Single(item => item.OriginalName == "trigger_wait").ModelDefinition.InputSchema
            .GetProperty("properties").GetProperty("conditions").GetProperty("minItems").GetInt32().ShouldBe(1);
        var canonical = session.ValidateArguments(tool, "{\"executable\":\"dotnet\"}");
        using var canonicalJson = JsonDocument.Parse(canonical);
        canonicalJson.RootElement.GetProperty("executable").GetString().ShouldBe("dotnet");
        canonicalJson.RootElement.TryGetProperty("workingDirectory", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldWaitForFileTextAndIdleOverStdio()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-trigger-text").FullName;
        try
        {
            var log = Path.Combine(root, "build.log");
            await File.WriteAllTextAsync(log, "build 42 done\n", TestContext.Current.CancellationToken);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            // The same text is a literal here, so "\d+" is a backslash and a letter, not a pattern.
            (await Structured(session, "trigger_wait", new
                {
                    conditions = new[] { new { type = "file_contains", path = log, pattern = "build \\d+ done" } },
                    timeoutMs = 200
                }, token)).GetProperty("outcome").GetString().ShouldBe("timeout");
            var matched = await Structured(session, "trigger_wait", new
            {
                conditions = new[] { new { type = "file_contains", path = log, pattern = "build \\d+ done", regex = true } },
                timeoutMs = 5000
            }, token);
            matched.GetProperty("outcome").GetString().ShouldBe("triggered");
            matched.GetProperty("observed")[0].GetProperty("matched").GetBoolean().ShouldBeTrue();
            // A text condition says what it read, so a miss cannot be mistaken for a shorter file.
            matched.GetProperty("observed")[0].GetProperty("searchedBytes").GetInt64()
                .ShouldBe(new FileInfo(log).Length);
            matched.GetProperty("observed")[0].GetProperty("olderTextUnsearched").GetBoolean().ShouldBeFalse();

            var idle = await Structured(session, "trigger_wait", new
            {
                conditions = new[] { new { type = "file_idle", path = log, quietMs = 100 } },
                timeoutMs = 5000
            }, token);
            idle.GetProperty("outcome").GetString().ShouldBe("triggered");
            idle.GetProperty("type").GetString().ShouldBe("file_idle");

            // A field the type does not read is refused with the condition it belongs to, so a model
            // fixes the right one instead of watching a condition that silently ignores it.
            var refused = await Structured(session, "trigger_wait", new
            {
                conditions = new[] { new { type = "file_idle", path = log } },
                timeoutMs = 200
            }, token);
            refused.GetProperty("outcome").GetString().ShouldBe("error");
            refused.GetProperty("error").GetString()!.ShouldContain("requires quietMs");

            // The same silence over a whole directory: every entry directly inside it belongs to the
            // wait, so a build that keeps writing into it is not idle.
            var output = Path.Combine(root, "output");
            Directory.CreateDirectory(output);
            var directory = await Structured(session, "trigger_wait", new
            {
                conditions = new[] { new { type = "directory_idle", path = output, quietMs = 100 } },
                timeoutMs = 5000
            }, token);
            directory.GetProperty("outcome").GetString().ShouldBe("triggered");
            directory.GetProperty("type").GetString().ShouldBe("directory_idle");

            var description = session.Tools.Single(item => item.OriginalName == "trigger_wait").ModelDefinition.Description;
            description.ShouldContain("file_contains");
            description.ShouldContain("file_idle");
            description.ShouldContain("directory_idle");
            description.ShouldContain("process_output_contains");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldWaitForManagedOutputToContainAPatternOverStdio()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await using var session = await CreateFactory().OpenAsync([], ToolRunContext.None, timeout.Token);
        var token = timeout.Token;

        var run = await Structured(session, "process_run", new
        {
            executable = "dotnet", arguments = (string[])["--info"], workingDirectory = AppContext.BaseDirectory,
            timeoutMs = 60000, waitTimeoutMs = 0
        }, token);
        var handle = run.GetProperty("processId").GetString();
        var completed = await Structured(session, "trigger_wait", new
        {
            conditions = new[] { new { type = "process_completed", processSessionId = handle } },
            timeoutMs = 60000
        }, token);
        completed.GetProperty("outcome").GetString().ShouldBe("triggered");
        var output = completed.GetProperty("processResult").GetProperty("stdout").GetString()!;
        output.ShouldNotBeNullOrWhiteSpace();

        // A pattern taken from the command's own output is what it printed, not what its docs say.
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        var matched = await Structured(session, "trigger_wait", new
        {
            conditions = new[] { new { type = "process_output_contains", processSessionId = handle, pattern = line } },
            timeoutMs = 10000
        }, token);
        matched.GetProperty("outcome").GetString().ShouldBe("triggered");
        matched.GetProperty("observed")[0].GetProperty("matched").GetBoolean().ShouldBeTrue();
        var absent = await Structured(session, "trigger_wait", new
        {
            conditions = new[] { new { type = "process_output_contains", processSessionId = handle,
                pattern = "ai-client-pattern-that-is-never-printed" } },
            timeoutMs = 300
        }, token);
        absent.GetProperty("outcome").GetString().ShouldBe("timeout");
        absent.GetProperty("observed")[0].GetProperty("matched").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldGrantAndCleanUpOnlyTheCurrentChatTemporaryDirectory()
    {
        var temporary = NewTemporaryDirectory();
        var projectId = Guid.NewGuid();
        var chatId = Guid.NewGuid();
        var otherChatId = Guid.NewGuid();
        var directory = temporary.GetOrCreate(projectId, chatId);
        var otherDirectory = temporary.GetOrCreate(projectId, otherChatId);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using (var session = await new DefaultToolSessionFactory(new ToolResultModelProjector(),
                             new JsonSchemaCache(), temporary, new LocalToolEnvironment())
                             .OpenAsync([], new ToolRunContext(projectId, chatId, chatId, true), timeout.Token))
            {
                var description = session.Tools.Single(item => item.OriginalName == "list_allowed_directories")
                    .ModelDefinition.Description;
                description.ShouldContain("chat's scratch directory");
                description.ShouldContain("intermediate files");
                var grants = (await Structured(session, "list_allowed_directories", new { }, timeout.Token))
                    .GetProperty("directories").EnumerateArray().ToArray();
                grants.Length.ShouldBe(1);
                grants[0].GetProperty("root").GetString().ShouldBe(directory);
                grants[0].GetProperty("purpose").GetString().ShouldBe("chatTemporary");
                grants[0].GetProperty("capabilities").EnumerateArray()
                    .Select(item => item.GetString()).ShouldBe(["delete", "edit", "read", "write"]);

                var file = Path.Combine(directory, "output.txt");
                (await Structured(session, "write_file", new { path = file, content = "result" }, timeout.Token))
                    .GetProperty("created").GetBoolean().ShouldBeTrue();
                (await Structured(session, "read_text_file", new { path = file }, timeout.Token))
                    .GetProperty("content").GetString().ShouldBe("result");
                (await Structured(session, "read_text_file", new { path = Path.Combine(otherDirectory, "secret.txt") }, timeout.Token))
                    .GetProperty("error").GetString()!.ShouldContain("No directory grant");
            }

            temporary.DeleteChat(projectId, chatId);
            Directory.Exists(directory).ShouldBeFalse();
            Directory.Exists(otherDirectory).ShouldBeTrue();
            temporary.DeleteProject(projectId);
            Directory.Exists(otherDirectory).ShouldBeFalse();
        }
        finally { temporary.DeleteProject(projectId); }
    }

    [Fact]
    public async Task ShouldReportMissingExecutable()
    {
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("nonexistent-ai-client-test-command", [], AppContext.BaseDirectory), CancellationToken.None);
        result.ExitCode.ShouldBeNull();
        result.Error.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ShouldCaptureBothStreamsAndNonZeroExitWithoutDeadlock()
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", "[Console]::Out.Write(('x' * 100000)); [Console]::Error.Write(('y' * 100000)); exit 7"], AppContext.BaseDirectory), CancellationToken.None);
        result.ExitCode.ShouldBe(7);
        result.Stdout.Length.ShouldBe(ProcessRunner.OutputLimit);
        result.Stderr.Length.ShouldBe(ProcessRunner.OutputLimit);
        result.Truncated.ShouldBeTrue();
    }

    [Fact]
    public async Task ShouldTimeoutAndHonorCancellation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var request = new ProcessRequest("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30"], AppContext.BaseDirectory, 300);
        var result = await new ProcessRunner().RunAsync(request, CancellationToken.None);
        result.TimedOut.ShouldBeTrue();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Should.ThrowAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(request with { TimeoutMs = 600000 }, cancel.Token));
    }

    [Fact]
    public async Task ShouldReportTheMemoryLimitOfTheProcessTree()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Native memory, so the refusal comes from the job rather than from a managed heap limit.
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", "[Runtime.InteropServices.Marshal]::AllocHGlobal([IntPtr]1GB) | Out-Null"],
            AppContext.BaseDirectory, 60000, ChildProcessLimits.Create(ChildProcessLimits.MinimumMemoryMb, null)), CancellationToken.None);
        result.LimitExceeded.ShouldBe(ChildProcessJob.Memory, result.ToString());
        result.ExitCode.ShouldNotBe(0);
    }

    [Fact]
    public async Task ShouldReportTheProcessLimitOfTheProcessTree()
    {
        if (!OperatingSystem.IsWindows()) return;
        // cmd rather than PowerShell: a cold PowerShell on a fresh CI runner could take the whole
        // deadline before it started anything. With one process allowed, the first child is refused.
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("cmd.exe",
            ["/d", "/c", "cmd /d /c exit 0"],
            AppContext.BaseDirectory, 60000, ChildProcessLimits.Create(null, 1)), CancellationToken.None);
        result.LimitExceeded.ShouldBe(ChildProcessJob.Processes, result.ToString());
    }

    [Fact]
    public async Task ShouldRunAnOrdinaryCommandWithinTheDefaultLimits()
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", "(Get-Process -Id $PID).PriorityClass"], AppContext.BaseDirectory, 60000), CancellationToken.None);
        result.ExitCode.ShouldBe(0, result.ToString());
        result.Stdout.Trim().ShouldBe("BelowNormal", result.ToString());
        result.LimitExceeded.ShouldBeNull(result.ToString());
    }

    [Theory]
    [InlineData(ChildProcessLimits.MinimumMemoryMb - 1, null)]
    [InlineData(int.MaxValue, null)]
    [InlineData(null, 0)]
    [InlineData(null, ChildProcessLimits.MaximumProcesses + 1)]
    public void ShouldRejectProcessLimitsOutsideSupportedRange(int? memoryLimitMb, int? processLimit)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => ChildProcessLimits.Create(memoryLimitMb, processLimit));
    }

    [Fact]
    public void ShouldDefaultToHalfOfMemoryCappedAndAllowUpToThreeQuarters()
    {
        var physicalMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
        ChildProcessLimits.DefaultMemoryMb.ShouldBe((int)Math.Max(Math.Min(physicalMb / 2, ChildProcessLimits.DefaultMemoryCapMb), ChildProcessLimits.MinimumMemoryMb));
        ChildProcessLimits.MaximumMemoryMb.ShouldBe((int)Math.Max(physicalMb * 3 / 4, ChildProcessLimits.MinimumMemoryMb));
        ChildProcessLimits.Create(null, null).ShouldBe(ChildProcessLimits.Default);
        ChildProcessLimits.Default.Processes.ShouldBe(ChildProcessLimits.DefaultProcesses);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(86400001)]
    public async Task ShouldRejectProcessTimeoutOutsideSupportedRange(int timeoutMs)
    {
        await Should.ThrowAsync<ArgumentException>(() => new ProcessRunner().RunAsync(
            new ProcessRequest("dotnet", [], AppContext.BaseDirectory, timeoutMs), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ShouldDenyFileSystemAccessWithoutGrant()
    {
        var guard = new PathGuard(new Grants());
        guard.Grants.ShouldBeEmpty();
        Should.Throw<GrantException>(() => guard.Resolve(AppContext.BaseDirectory, GrantCapability.Read));
    }

    [Fact]
    public void ShouldEnforceCapabilitiesAndContainment()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-guard").FullName;
        try
        {
            var nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
            var guard = new PathGuard(new Grants(new DirectoryGrantSpec(root, true, new HashSet<GrantCapability> { GrantCapability.Read })));

            guard.Resolve(Path.Combine(nested, "file.txt"), GrantCapability.Read).ShouldBe(Path.Combine(nested, "file.txt"));
            Should.Throw<GrantException>(() => guard.Resolve(Path.Combine(root, "file.txt"), GrantCapability.Write));
            Should.Throw<GrantException>(() => guard.Resolve(Path.Combine(root, "..", "outside.txt"), GrantCapability.Read));
            Should.Throw<GrantException>(() => guard.Resolve("relative.txt", GrantCapability.Read));

            var shallow = new PathGuard(new Grants(new DirectoryGrantSpec(root, false, new HashSet<GrantCapability> { GrantCapability.Read })));
            shallow.Resolve(Path.Combine(root, "file.txt"), GrantCapability.Read).ShouldNotBeNullOrEmpty();
            Should.Throw<GrantException>(() => shallow.Resolve(Path.Combine(nested, "file.txt"), GrantCapability.Read));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ShouldResolveGrantRootsFromEnvironment()
    {
        var previous = Environment.GetEnvironmentVariable(EnvironmentGrantSource.Variable);
        try
        {
            Environment.SetEnvironmentVariable(EnvironmentGrantSource.Variable, JsonSerializer.Serialize(new[]
            {
                new { root = AppContext.BaseDirectory, recursive = true, capabilities = (string[])["read", "write", "nonsense"] },
                new { root = "relative", recursive = true, capabilities = (string[])["read"] },
                new { root = AppContext.BaseDirectory, recursive = true, capabilities = (string[])[] }
            }));
            var grant = new PathGuard(new EnvironmentGrantSource()).Grants.ShouldHaveSingleItem();
            grant.Capabilities.ShouldBe(new HashSet<GrantCapability> { GrantCapability.Read, GrantCapability.Write });

            Environment.SetEnvironmentVariable(EnvironmentGrantSource.Variable, "{ not json");
            new PathGuard(new EnvironmentGrantSource()).Grants.ShouldBeEmpty();
        }
        finally { Environment.SetEnvironmentVariable(EnvironmentGrantSource.Variable, previous); }
    }

    [Fact]
    public void ShouldExtractMarkdownFromHtml()
    {
        var markdown = new HtmlText().ToMarkdown(
            "<html><head><title>t</title><style>body{}</style></head><body><nav>skip</nav>"
            + "<main><h1>Title</h1><p>Hello &amp; welcome</p><ul><li>one</li><li><a href=\"https://example.com\">two</a></li></ul>"
            + "<script>alert(1)</script></main></body></html>");
        markdown.ShouldContain("# Title");
        markdown.ShouldContain("Hello & welcome");
        markdown.ShouldContain("- one");
        markdown.ShouldContain("[two](https://example.com)");
        markdown.ShouldNotContain("alert");
        markdown.ShouldNotContain("body{}");
        markdown.ShouldNotContain("<");
    }

    [Fact]
    public async Task ShouldSkipWhatTheRepositoryIgnores()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-gitignore").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".git", "info"));
            File.WriteAllText(Path.Combine(root, ".git", "info", "exclude"), "worktrees/\n");
            File.WriteAllText(Path.Combine(root, ".gitignore"), "*.log\n/out/\n!keep.log\n");
            Directory.CreateDirectory(Path.Combine(root, "src", "out"));
            File.WriteAllText(Path.Combine(root, "src", "code.cs"), "needle");
            File.WriteAllText(Path.Combine(root, "src", "out", "built.cs"), "needle");
            File.WriteAllText(Path.Combine(root, "src", ".gitignore"), "generated.cs\n");
            File.WriteAllText(Path.Combine(root, "src", "generated.cs"), "needle");
            File.WriteAllText(Path.Combine(root, "trace.log"), "needle");
            File.WriteAllText(Path.Combine(root, "keep.log"), "needle");
            Directory.CreateDirectory(Path.Combine(root, "out"));
            File.WriteAllText(Path.Combine(root, "out", "top.cs"), "needle");
            Directory.CreateDirectory(Path.Combine(root, "worktrees", "copy"));
            File.WriteAllText(Path.Combine(root, "worktrees", "copy", "code.cs"), "needle");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"], IsPrimary: true)], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            // "/out/" is anchored to the root, so src/out stays; a nested .gitignore applies below it.
            string[] expected = ["keep.log", Path.Combine("src", "code.cs"), Path.Combine("src", "out", "built.cs")];
            (await Structured(session, "search_files", new { pattern = "*.*" }, token))
                .GetProperty("matches").EnumerateArray().Select(item => item.GetString())
                .Where(match => match != ".gitignore" && match != Path.Combine("src", ".gitignore"))
                .ShouldBe(expected, ignoreOrder: true);
            (await Structured(session, "grep_files", new { query = "needle" }, token))
                .GetProperty("files").EnumerateArray().Select(item => item.GetProperty("path").GetString())
                .ShouldBe(expected, ignoreOrder: true);
            (await Structured(session, "directory_tree", new { path = root }, token))
                .GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("path").GetString())
                .ShouldNotContain(entry => entry!.StartsWith("worktrees", StringComparison.Ordinal) || entry == "trace.log");
            (await Structured(session, "grep_files", new { path = root, query = "needle", excludeDefaults = false }, token))
                .GetProperty("totalMatches").GetInt32().ShouldBe(7);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldReadALargeOrCrlfFileCompactlyAndWriteItBack()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-read-compact").FullName;
        try
        {
            var crlf = Path.Combine(root, "windows.txt");
            File.WriteAllText(crlf, "alpha\r\nbeta\r\n");
            var large = Path.Combine(root, "large.txt");
            File.WriteAllText(large, string.Concat(Enumerable.Range(1, 2500).Select(index => $"line {index}\n")));
            var wide = Path.Combine(root, "wide.txt");
            File.WriteAllText(wide, string.Concat(Enumerable.Range(1, 1000).Select(index => $"{index:D4}{new string('x', 95)}\n")));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read", "write"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var read = await Structured(session, "read_text_file", new { path = crlf }, token);
            read.GetProperty("content").GetString().ShouldBe("alpha\nbeta\n");
            read.GetProperty("lineEndings").GetString().ShouldBe("CRLF");
            (await Structured(session, "read_multiple_files", new { paths = (string[])[crlf] }, token))
                .GetProperty("files")[0].GetProperty("content").GetString().ShouldBe("alpha\nbeta\n");
            // What was read comes back with the file's own line breaks.
            await Structured(session, "write_file", new { path = crlf, content = "alpha\ngamma\n" }, token);
            (await File.ReadAllTextAsync(crlf, token)).ShouldBe("alpha\r\ngamma\r\n");

            // A read without a range stops after a whole line and says how much is left.
            var start = await Structured(session, "read_text_file", new { path = large }, token);
            start.GetProperty("truncated").GetBoolean().ShouldBeTrue();
            start.GetProperty("lineCount").GetInt32().ShouldBe(2000);
            start.GetProperty("totalLines").GetInt32().ShouldBe(2500);
            start.GetProperty("content").GetString()!.ShouldEndWith("line 2000\n");
            (await Structured(session, "read_text_file", new { path = large, offset = 2001 }, token))
                .GetProperty("lineCount").GetInt32().ShouldBe(500);
            // A range cannot take in more than a whole read: a large file is read in parts.
            var ranged = await Structured(session, "read_text_file", new { path = wide, offset = 1, limit = 1000 }, token);
            ranged.GetProperty("truncated").GetBoolean().ShouldBeTrue();
            ranged.GetProperty("lineCount").GetInt32().ShouldBe(512);
            (await Structured(session, "read_text_file", new { path = wide }, token))
                .GetProperty("lineCount").GetInt32().ShouldBe(512);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldSkipDefaultExcludedDirectoriesUnlessDisabled()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-tree-excludes").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "src", "keep.txt"), "keep");
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/master");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var defaultTree = await Structured(session, "directory_tree", new { path = root }, token);
            var defaultTreePaths = defaultTree.GetProperty("entries").EnumerateArray()
                .Select(entry => entry.GetProperty("path").GetString()).ToArray();
            defaultTreePaths.ShouldNotContain(entry => entry!.Contains(".git", StringComparison.Ordinal));
            defaultTreePaths.ShouldContain(Path.Combine("src", "keep.txt"));

            var fullTree = await Structured(session, "directory_tree", new { path = root, excludeDefaults = false }, token);
            fullTree.GetProperty("entries").EnumerateArray()
                .Select(entry => entry.GetProperty("path").GetString())
                .ShouldContain(entry => entry!.Contains(".git", StringComparison.Ordinal));

            var defaultSearch = await Structured(session, "search_files", new { path = root, pattern = "*" }, token);
            defaultSearch.GetProperty("matches").EnumerateArray().Select(item => item.GetString())
                .ShouldNotContain(match => match!.Contains(".git", StringComparison.Ordinal));

            var fullSearch = await Structured(session, "search_files", new { path = root, pattern = "*", excludeDefaults = false }, token);
            fullSearch.GetProperty("matches").EnumerateArray().Select(item => item.GetString())
                .ShouldContain(match => match!.Contains(".git", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    // Reproduces the incident this guards against: a single directory_tree call whose entry
    // count was well within its (much higher) count cap still produced ~1.4MB of doubly
    // serialized JSON, large enough that the model's endpoint rejected the next turn outright.
    // Names are padded to a fixed, generous length so the truncation point is dominated by the
    // name itself rather than by how long the OS's temp path happens to be on the machine running
    // the test, and stays well under the pre-existing per-tool entry-count caps (20000 / 5000 /
    // 1000) — proving these are new, size-based truncations, not the old count-based ones.
    [Fact]
    public async Task ShouldTruncateResultsOnTotalSizeBelowTheEntryCountCaps()
    {
        const int fileCount = 1500;
        var root = Directory.CreateTempSubdirectory("ai-client-tree-budget").FullName;
        try
        {
            for (var index = 0; index < fileCount; index++)
            {
                var name = index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture).PadRight(116, 'x') + ".txt";
                File.WriteAllBytes(Path.Combine(root, name), []);
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var tree = await Structured(session, "directory_tree", new { path = root }, token);
            tree.GetProperty("truncated").GetBoolean().ShouldBeTrue();
            tree.GetProperty("entries").GetArrayLength().ShouldBeInRange(1, fileCount - 1);

            var list = await Structured(session, "list_directory", new { path = root }, token);
            list.GetProperty("truncated").GetBoolean().ShouldBeTrue();
            list.GetProperty("entries").GetArrayLength().ShouldBeInRange(1, fileCount - 1);

            var search = await Structured(session, "search_files", new { path = root, pattern = "*.txt" }, token);
            search.GetProperty("truncated").GetBoolean().ShouldBeTrue();
            // Below the tool's own 1000-match count cap: without the size cap, this fixture would
            // have hit exactly that count cap instead.
            search.GetProperty("matches").GetArrayLength().ShouldBeInRange(1, 999);
        }
        finally { Directory.Delete(root, true); }
    }

    // Regression for a real incident: a tool result containing Cyrillic (or any non-ASCII) text
    // was escaped to `\uXXXX` once when the built-in server built it, then escaped a second time
    // ("\\uXXXX", 7 characters per source character) when the Host serialized the whole result
    // into the string that becomes this tool call's persisted chat message — the same string
    // replayed as context on every later turn. A few genuinely large Russian-language docs pushed
    // one chat over a model's context limit purely on this escaping overhead.
    [Fact]
    public async Task ShouldNotEscapeNonAsciiTextInToolResults()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-non-ascii").FullName;
        try
        {
            // Long enough that fixed JSON scaffolding (field names and the echoed path) is
            // negligible next to the source text, so the assertion below is actually measuring
            // the escaping fix rather than per-call overhead.
            var text = string.Concat(Enumerable.Repeat("Привет, мир! Это тестовый файл с кириллицей.\n", 100));
            var file = Path.Combine(root, "sample.txt");
            await File.WriteAllTextAsync(file, text, TestContext.Current.CancellationToken);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var tool = session.Tools.Single(item => item.OriginalName == "read_text_file");
            var result = await session.CallAsync(tool, JsonSerializer.Serialize(new { path = file }), null, timeout.Token);

            result.ModelContent.ShouldContain("Привет, мир!");
            result.ModelContent.ShouldNotContain("\\u04");
            // Successful structured content now wins over the duplicate text block. The remaining
            // overhead is the structured result's field names and path; Unicode text stays literal.
            result.ModelContent.Length.ShouldBeLessThan(text.Length * 4);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldDeleteFilesAndDirectoriesWithinGrantOverStdio()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-delete").FullName;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read", "write", "edit", "delete"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var directory = Path.Combine(root, "sub");
            var file = Path.Combine(directory, "sample.txt");
            (await Structured(session, "create_directory", new { path = directory }, token))
                .GetProperty("created").GetBoolean().ShouldBeTrue();
            (await Structured(session, "write_file", new { path = file, content = "alpha\n" }, token))
                .GetProperty("created").GetBoolean().ShouldBeTrue();

            // The size is reported for the file that was removed, not for whatever is left behind.
            var deleted = await Structured(session, "delete_file", new { path = file }, token);
            deleted.GetProperty("deleted").GetBoolean().ShouldBeTrue();
            deleted.GetProperty("bytes").GetInt64().ShouldBe(6);
            File.Exists(file).ShouldBeFalse();
            // A second call has nothing left to remove, and says so instead of claiming success.
            (await Structured(session, "delete_file", new { path = file }, token))
                .GetProperty("deleted").GetBoolean().ShouldBeFalse();

            // Each tool owns one kind of path and points at the other one rather than guessing.
            (await Structured(session, "delete_file", new { path = directory }, token))
                .GetProperty("error").GetString()!.ShouldContain("Use delete_directory");
            (await Structured(session, "delete_file", new { path = Path.Combine(root, "absent.txt") }, token))
                .GetProperty("error").GetString().ShouldBe("File does not exist.");
            var plain = Path.Combine(root, "plain.txt");
            File.WriteAllText(plain, "plain");
            (await Structured(session, "delete_directory", new { path = plain }, token))
                .GetProperty("error").GetString()!.ShouldContain("Use delete_file");
            File.Exists(plain).ShouldBeTrue();
            (await Structured(session, "delete_directory", new { path = Path.Combine(root, "absent") }, token))
                .GetProperty("error").GetString().ShouldBe("Directory does not exist.");

            // Without `recursive` a non-empty directory is refused and stays where it is.
            var nested = Path.Combine(directory, "nested");
            (await Structured(session, "create_directory", new { path = nested }, token))
                .GetProperty("created").GetBoolean().ShouldBeTrue();
            File.WriteAllText(Path.Combine(nested, "keep.txt"), "keep");
            (await Structured(session, "delete_directory", new { path = directory }, token))
                .GetProperty("error").GetString()!.ShouldContain("recursive: true");
            Directory.Exists(directory).ShouldBeTrue();
            File.Exists(Path.Combine(nested, "keep.txt")).ShouldBeTrue();

            var recursive = await Structured(session, "delete_directory", new { path = directory, recursive = true }, token);
            recursive.GetProperty("deleted").GetBoolean().ShouldBeTrue();
            recursive.GetProperty("recursive").GetBoolean().ShouldBeTrue();
            Directory.Exists(directory).ShouldBeFalse();

            var empty = Path.Combine(root, "empty");
            (await Structured(session, "create_directory", new { path = empty }, token))
                .GetProperty("created").GetBoolean().ShouldBeTrue();
            (await Structured(session, "delete_directory", new { path = empty }, token))
                .GetProperty("deleted").GetBoolean().ShouldBeTrue();
            Directory.Exists(empty).ShouldBeFalse();

            // The grant boundary applies to deletion exactly as it does to writing.
            var outside = Path.Combine(Path.GetTempPath(), "ai-client-delete-outside.txt");
            File.WriteAllText(outside, "no");
            try
            {
                (await Structured(session, "delete_file", new { path = outside }, token))
                    .GetProperty("error").GetString()!.ShouldContain("No directory grant");
                File.Exists(outside).ShouldBeTrue();
            }
            finally { File.Delete(outside); }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldRefuseDeletionUnderAGrantWithoutTheDeleteCapability()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-delete-capability").FullName;
        try
        {
            var file = Path.Combine(root, "sample.txt");
            File.WriteAllText(file, "alpha");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            // Read/write is not delete: an ordinary editing grant must not be able to unlink a file.
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read", "write", "edit"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            (await Structured(session, "delete_file", new { path = file }, token))
                .GetProperty("error").GetString()!.ShouldContain("No directory grant");
            (await Structured(session, "delete_directory", new { path = root, recursive = true }, token))
                .GetProperty("error").GetString()!.ShouldContain("No directory grant");
            File.Exists(file).ShouldBeTrue();
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldReadWriteAndEditWithinGrantOverStdio()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-files").FullName;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read", "write", "edit", "delete"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var listed = (await Structured(session, "list_allowed_directories", new { }, token))
                .GetProperty("directories").EnumerateArray().Single();
            listed.GetProperty("purpose").GetString().ShouldBe("project");
            listed.GetProperty("capabilities").EnumerateArray().Select(item => item.GetString())
                .ShouldBe(["delete", "edit", "read", "write"]);

            var file = Path.Combine(root, "src", "sample.txt");
            (await Structured(session, "create_directory", new { path = Path.Combine(root, "src") }, token))
                .GetProperty("created").GetBoolean().ShouldBeTrue();
            (await Structured(session, "write_file", new { path = file, content = "alpha\nbeta\n" }, token))
                .GetProperty("created").GetBoolean().ShouldBeTrue();
            (await Structured(session, "read_text_file", new { path = file }, token))
                .GetProperty("content").GetString().ShouldBe("alpha\nbeta\n");
            var last = await Structured(session, "read_text_file", new { path = file, tail = 1 }, token);
            last.GetProperty("content").GetString().ShouldBe("beta");
            last.GetProperty("truncated").GetBoolean().ShouldBeFalse();
            var range = await Structured(session, "read_text_file", new { path = file, offset = 2, limit = 1 }, token);
            range.GetProperty("content").GetString().ShouldBe("beta");
            range.GetProperty("firstLine").GetInt32().ShouldBe(2);
            range.GetProperty("truncated").GetBoolean().ShouldBeFalse();
            var first = await Structured(session, "read_text_file", new { path = file, offset = 1, limit = 1 }, token);
            first.GetProperty("content").GetString().ShouldBe("alpha");
            // Exactly the lines asked for came back: that is not a cut, though the file goes on.
            first.GetProperty("truncated").GetBoolean().ShouldBeFalse();
            (await Structured(session, "read_text_file", new { path = file, offset = 9 }, token))
                .GetProperty("error").GetString()!.ShouldContain("past its end");

            var edits = new[] { new { oldText = "beta", newText = "gamma" } };
            (await Structured(session, "edit_file", new { path = file, edits, dryRun = true }, token))
                .GetProperty("diff").GetString()!.ShouldContain("-beta");
            (await Structured(session, "read_text_file", new { path = file }, token))
                .GetProperty("content").GetString()!.ShouldContain("beta");
            (await Structured(session, "edit_file", new { path = file, edits }, token))
                .GetProperty("applied").GetInt32().ShouldBe(1);
            (await Structured(session, "read_text_file", new { path = file }, token))
                .GetProperty("content").GetString()!.ShouldContain("gamma");
            (await Structured(session, "edit_file", new { path = file, edits }, token))
                .GetProperty("error").GetString()!.ShouldContain("was not found");
            // The call carries a long insertion already; its diff shows only the ends of it.
            var inserted = string.Join('\n', Enumerable.Range(1, 100).Select(index => $"row {index}"));
            var longDiff = (await Structured(session, "edit_file",
                new { path = file, edits = new[] { new { oldText = "gamma", newText = "gamma\n" + inserted } } }, token))
                .GetProperty("diff").GetString()!;
            longDiff.ShouldContain("+row 11");
            longDiff.ShouldContain("@@ 77 added lines not shown @@");
            longDiff.ShouldContain("+row 100");
            longDiff.ShouldNotContain("+row 50");
            (await File.ReadAllTextAsync(file, token)).ShouldContain("row 50");
            (await Structured(session, "edit_file",
                new { path = file, edits = new[] { new { oldText = "gamma\n" + inserted, newText = "gamma" } } }, token))
                .GetProperty("diff").GetString()!.ShouldContain("@@ 77 removed lines not shown @@");

            (await Structured(session, "read_multiple_files", new { paths = (string[])[file] }, token))
                .GetProperty("files").EnumerateArray().Single().GetProperty("content").GetString()!.ShouldContain("gamma");
            (await Structured(session, "search_files", new { path = root, pattern = "*.txt" }, token))
                .GetProperty("matches").EnumerateArray().Single().GetString().ShouldBe(Path.Combine("src", "sample.txt"));
            (await Structured(session, "list_directory", new { path = root }, token))
                .GetProperty("entries").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("src");
            (await Structured(session, "directory_tree", new { path = root }, token))
                .GetProperty("entries").GetArrayLength().ShouldBe(2);
            (await Structured(session, "get_file_info", new { path = file }, token))
                .GetProperty("kind").GetString().ShouldBe("file");

            var moved = Path.Combine(root, "moved.txt");
            (await Structured(session, "move_file", new { source = file, destination = moved }, token))
                .GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
            File.Exists(moved).ShouldBeTrue();

            var outside = Path.Combine(Path.GetTempPath(), "ai-client-outside.txt");
            (await Structured(session, "write_file", new { path = outside, content = "no" }, token))
                .GetProperty("error").GetString()!.ShouldContain("No directory grant");
            File.Exists(outside).ShouldBeFalse();

            var relative = session.Tools.Single(item => item.OriginalName == "write_file");
            Should.Throw<ArgumentException>(() => session.ValidateArguments(relative, "{\"path\":\"relative.txt\",\"content\":\"x\"}"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldGrepFileContentsOverStdio()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-grep").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "one\ntwo needle here\nthree\nfour\nneedle again\n");
            File.WriteAllText(Path.Combine(root, "b.md"), "Needle in another file\n");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var plain = await Structured(session, "grep_files", new { path = root, query = "needle" }, token);
            plain.GetProperty("totalMatches").GetInt32().ShouldBe(2);
            plain.GetProperty("filesScanned").GetInt32().ShouldBe(2);
            var file = plain.GetProperty("files").EnumerateArray().Single();
            file.GetProperty("path").GetString().ShouldBe("a.txt");
            var first = file.GetProperty("matches").EnumerateArray().First();
            // Context nobody asked for is not sent as empty lists on every match.
            (!first.TryGetProperty("before", out var noContext) || noContext.ValueKind == JsonValueKind.Null).ShouldBeTrue();
            first.GetProperty("line").GetInt32().ShouldBe(2);
            first.GetProperty("column").GetInt32().ShouldBe(5);
            first.GetProperty("text").GetString().ShouldBe("two needle here");

            // Case-sensitive by default, so the second file only shows up when asked for.
            (await Structured(session, "grep_files", new { path = root, query = "needle", ignoreCase = true }, token))
                .GetProperty("files").GetArrayLength().ShouldBe(2);

            // A literal query is not a pattern; the same text as a regular expression is.
            (await Structured(session, "grep_files", new { path = root, query = "need.e" }, token))
                .GetProperty("totalMatches").GetInt32().ShouldBe(0);
            (await Structured(session, "grep_files", new { path = root, query = "need.e", isRegex = true }, token))
                .GetProperty("totalMatches").GetInt32().ShouldBe(2);

            var context = await Structured(session,
                "grep_files", new { path = Path.Combine(root, "a.txt"), query = "needle", contextLines = 2 }, token);
            var withContext = context.GetProperty("files").EnumerateArray().Single()
                .GetProperty("matches").EnumerateArray().First();
            withContext.GetProperty("before").EnumerateArray().Select(item => item.GetString()).ShouldBe(["one"]);
            withContext.GetProperty("after").EnumerateArray().Select(item => item.GetString()).ShouldBe(["three", "four"]);

            (await Structured(session, "grep_files", new { path = root, query = "needle", filePattern = "*.md", ignoreCase = true }, token))
                .GetProperty("files").EnumerateArray().Single()
                .GetProperty("path").GetString().ShouldBe("b.md");

            // Lookaround is unsupported by the non-backtracking engine, so it is matched by the
            // backtracking one instead: the same query still answers instead of failing.
            (await Structured(session, "grep_files", new { path = root, query = "(?=needle)", isRegex = true }, token))
                .GetProperty("totalMatches").GetInt32().ShouldBe(2);
            (await Structured(session, "grep_files", new { path = Path.Combine(root, "absent.txt"), query = "needle" }, token))
                .GetProperty("error").GetString().ShouldBe($"Nothing exists at the search path: {Path.Combine(root, "absent.txt")}");

            var outside = Path.Combine(Path.GetTempPath(), "ai-client-grep-outside");
            (await Structured(session, "grep_files", new { path = outside, query = "needle" }, token))
                .GetProperty("error").GetString()!.ShouldContain("No directory grant");
        }
        finally { Directory.Delete(root, true); }
    }

    // Three things a content search meets on a real repository and must not pass on to the model:
    // a binary file, a line long enough to fill the whole result by itself, and a file matching on
    // far more lines than anyone wants quoted back.
    [Fact]
    public async Task ShouldSkipBinaryFilesAndBoundLongLinesAndBusyFiles()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-grep-limits").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "image.bin"), [0x6E, 0x65, 0x65, 0x64, 0x6C, 0x65, 0x00, 0x01]);
            File.WriteAllText(Path.Combine(root, "long.txt"), new string('x', 5000) + "needle" + new string('y', 5000) + "\n");
            File.WriteAllText(Path.Combine(root, "busy.txt"), string.Concat(Enumerable.Repeat("needle\n", 40)));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var result = await Structured(session, "grep_files", new { path = root, query = "needle" }, token);
            result.GetProperty("filesSkipped").GetInt32().ShouldBe(1);
            result.GetProperty("filesScanned").GetInt32().ShouldBe(2);
            var files = result.GetProperty("files").EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!));
            files.Keys.ShouldNotContain("image.bin");

            // The long line comes back as a window around the match rather than in full, while the
            // reported column still points into the real line.
            var window = files["long.txt"].GetProperty("matches").EnumerateArray().Single();
            window.GetProperty("column").GetInt32().ShouldBe(5001);
            var text = window.GetProperty("text").GetString()!;
            text.Length.ShouldBeLessThan(500);
            text.ShouldContain("needle");

            // Every matching line is counted even though only a handful are quoted.
            var busy = files["busy.txt"];
            busy.GetProperty("matchCount").GetInt32().ShouldBe(40);
            busy.GetProperty("matches").GetArrayLength().ShouldBe(5);
            busy.GetProperty("truncated").GetBoolean().ShouldBeTrue();

            (await Structured(session, "grep_files", new { path = root, query = "needle", maxMatchesPerFile = 40 }, token))
                .GetProperty("files").EnumerateArray()
                .Single(item => Path.GetFileName(item.GetProperty("path").GetString()!) == "busy.txt")
                .GetProperty("matches").GetArrayLength().ShouldBe(40);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ShouldPackListReadAndUnpackArchiveWithinGrantOverStdio()
    {
        var root = Directory.CreateTempSubdirectory("ai-client-zip").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "src"));
            var nested = Directory.CreateDirectory(Path.Combine(source.FullName, "nested"));
            await File.WriteAllTextAsync(Path.Combine(nested.FullName, "note.txt"), "alpha\nbeta\n", TestContext.Current.CancellationToken);
            // A default-excluded directory must not end up in the archive any more than it ends up
            // in a directory listing.
            var skipped = Directory.CreateDirectory(Path.Combine(source.FullName, ".git"));
            await File.WriteAllTextAsync(Path.Combine(skipped.FullName, "HEAD"), "ref: refs/heads/master", TestContext.Current.CancellationToken);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read", "write", "edit", "delete"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;

            var bundle = Path.Combine(root, "test.mcpb");
            await File.WriteAllBytesAsync(bundle, AI.Infrastructure.Tests.Storage.McpBundleTests.Sample(), token);
            var inspected = await Structured(session, "mcp_bundle", new { path = bundle }, token);
            inspected.GetProperty("bundle").GetProperty("name").GetString().ShouldBe("sample");
            var hash = inspected.GetProperty("bundle").GetProperty("sha256").GetString();
            (await Structured(session, "mcp_bundle", new { path = bundle, operation = "verify", sha256 = hash }, token))
                .GetProperty("verified").GetBoolean().ShouldBeTrue();
            (await Structured(session, "mcp_bundle", new { path = bundle, operation = "verify", sha256 = "bad" }, token))
                .GetProperty("error").GetString()!.ShouldContain("mismatch");
            (await Structured(session, "mcp_bundle", new { path = Path.Combine(root, "..", "outside.mcpb") }, token))
                .GetProperty("error").GetString().ShouldNotBeNullOrWhiteSpace();

            var archive = Path.Combine(root, "bundle.zip");
            var created = await Structured(session, "zip_create", new { path = archive, paths = (string[])[source.FullName] }, token);
            created.GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
            created.GetProperty("entries").GetInt32().ShouldBe(1);
            File.Exists(archive).ShouldBeTrue();

            var listing = await Structured(session, "zip_list", new { path = archive }, token);
            listing.GetProperty("entryCount").GetInt32().ShouldBe(1);
            var entry = listing.GetProperty("entries").EnumerateArray().Single();
            entry.GetProperty("path").GetString().ShouldBe("src/nested/note.txt");
            entry.GetProperty("kind").GetString().ShouldBe("file");

            // The listing can be narrowed by a glob, and a pattern that matches nothing is not an error.
            (await Structured(session, "zip_list", new { path = archive, pattern = "*.md" }, token))
                .GetProperty("entries").GetArrayLength().ShouldBe(0);

            (await Structured(session, "zip_read", new { path = archive, entryPath = "src/nested/note.txt" }, token))
                .GetProperty("content").GetString().ShouldBe("alpha\nbeta\n");
            (await Structured(session, "zip_read", new { path = archive, entryPath = "src/nested/absent.txt" }, token))
                .GetProperty("error").GetString()!.ShouldContain("Use zip_list");

            var destination = Path.Combine(root, "out");
            var extracted = await Structured(session, "zip_extract", new { path = archive, destination }, token);
            extracted.GetProperty("files").GetArrayLength().ShouldBe(1);
            File.ReadAllText(Path.Combine(destination, "src", "nested", "note.txt")).ShouldBe("alpha\nbeta\n");

            // An existing file is refused before anything is written, unless the call asks for it.
            (await Structured(session, "zip_extract", new { path = archive, destination }, token))
                .GetProperty("error").GetString()!.ShouldContain("overwrite");
            (await Structured(session, "zip_extract", new { path = archive, destination, overwrite = true }, token))
                .GetProperty("files").GetArrayLength().ShouldBe(1);
            (await Structured(session, "zip_extract", new { path = archive, destination, pattern = "*.md", overwrite = true }, token))
                .GetProperty("files").GetArrayLength().ShouldBe(0);

            // Zip Slip: an entry whose name climbs out of the destination is refused as a whole,
            // and the file it aimed at is not created.
            var escape = Path.Combine(root, "escape.zip");
            using (var hostile = System.IO.Compression.ZipFile.Open(escape, System.IO.Compression.ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(hostile.CreateEntry("../escaped.txt").Open());
                writer.Write("owned");
            }

            (await Structured(session, "zip_extract", new { path = escape, destination = Path.Combine(root, "slip") }, token))
                .GetProperty("error").GetString()!.ShouldContain("outside the destination");
            File.Exists(Path.Combine(root, "escaped.txt")).ShouldBeFalse();

            // A path outside every grant is refused, for reading an archive and for writing one.
            var outside = Path.Combine(Path.GetTempPath(), "ai-client-zip-outside.zip");
            (await Structured(session, "zip_list", new { path = outside }, token))
                .GetProperty("error").GetString()!.ShouldContain("No directory grant");
            (await Structured(session, "zip_create", new { path = outside, paths = (string[])[archive] }, token))
                .GetProperty("error").GetString()!.ShouldContain("No directory grant");
            File.Exists(outside).ShouldBeFalse();

            // A file that is not an archive is reported as such rather than as a crash.
            var plain = Path.Combine(root, "plain.txt");
            await File.WriteAllTextAsync(plain, "not a zip", TestContext.Current.CancellationToken);
            (await Structured(session, "zip_list", new { path = plain }, token))
                .GetProperty("error").GetString()!.ShouldContain("Not a valid zip archive");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<JsonElement> Structured(IToolSession session, string name, object arguments, CancellationToken token)
    {
        var tool = session.Tools.Single(item => item.OriginalName == name);
        var result = await session.CallAsync(tool, JsonSerializer.Serialize(arguments), null, token);
        return result.StructuredContent ?? throw new InvalidOperationException($"Tool '{name}' returned no structured content.");
    }

    // A header-only sample is enough: the tool reads the dimensions from the header and never
    // decodes the pixels, so a full image would add nothing but bytes to the test.
    private static byte[] PngHeader(int width, int height)
    {
        var data = new byte[33];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(data, 0);
        System.Text.Encoding.ASCII.GetBytes("IHDR").CopyTo(data, 12);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        return data;
    }

    private static byte[] JpegHeader(int width, int height)
    {
        var data = new byte[30];
        data[0] = 0xFF;
        data[1] = 0xD8;
        // APP0 with a 14-byte payload, then SOF0, where the height and width are stored.
        data[2] = 0xFF;
        data[3] = 0xE0;
        data[4] = 0x00;
        data[5] = 0x10;
        data[20] = 0xFF;
        data[21] = 0xC0;
        data[22] = 0x00;
        data[23] = 0x11;
        data[24] = 0x08;
        System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(25), (short)height);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(27), (short)width);
        data[29] = 0x03;
        return data;
    }

    [Fact]
    public async Task ShouldReturnThePictureItselfRatherThanOnlyItsMetadata()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var root = Path.Combine(Path.GetTempPath(), "ai-client-image-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var session = await CreateFactory().OpenAsync(
                [new ToolDirectoryGrant(root, true, ["read"])], ToolRunContext.None, timeout.Token);
            var token = timeout.Token;
            var tool = session.Tools.Single(item => item.OriginalName == "read_image_file");

            var image = Path.Combine(root, "picture.png");
            await File.WriteAllBytesAsync(image, PngHeader(3, 2), token);
            var result = await session.CallAsync(tool, JsonSerializer.Serialize(new { path = image }), null, token);

            result.IsError.ShouldBeFalse();
            var structured = result.StructuredContent!.Value;
            structured.GetProperty("mediaType").GetString().ShouldBe("image/png");
            structured.GetProperty("width").GetInt32().ShouldBe(3);
            structured.GetProperty("height").GetInt32().ShouldBe(2);
            structured.GetProperty("attached").GetBoolean().ShouldBeTrue();
            // This is the whole point: the bytes travel with the result, so a multimodal model can
            // look at the picture instead of guessing from a path and a size.
            var block = result.Content.Single(item => item.Kind == ToolContentKind.Image);
            block.MimeType.ShouldBe("image/png");
            block.Data.ShouldBe(File.ReadAllBytes(image));

            // The dimensions come from the header of each format, not from the file name.
            var jpeg = Path.Combine(root, "picture.jpg");
            await File.WriteAllBytesAsync(jpeg, JpegHeader(7, 5), token);
            var jpegResult = await Structured(session, "read_image_file", new { path = jpeg }, token);
            jpegResult.GetProperty("mediaType").GetString().ShouldBe("image/jpeg");
            jpegResult.GetProperty("width").GetInt32().ShouldBe(7);
            jpegResult.GetProperty("height").GetInt32().ShouldBe(5);

            // A file that is not an image points at the tool that reads it instead.
            var text = Path.Combine(root, "note.txt");
            await File.WriteAllTextAsync(text, "hello", token);
            var notAnImage = await session.CallAsync(tool, JsonSerializer.Serialize(new { path = text }), null, token);
            notAnImage.IsError.ShouldBeTrue();
            notAnImage.StructuredContent!.Value.GetProperty("error").GetString()!.ShouldContain("read_text_file");
            notAnImage.Content.ShouldAllBe(item => item.Kind != ToolContentKind.Image);

            // Refusal outside every grant, and a refusal never carries image bytes.
            var outside = Path.Combine(Path.GetTempPath(), "ai-client-image-outside.png");
            var denied = await session.CallAsync(tool, JsonSerializer.Serialize(new { path = outside }), null, token);
            denied.IsError.ShouldBeTrue();
            denied.StructuredContent!.Value.GetProperty("error").GetString()!.ShouldContain("No directory grant");
            denied.Content.ShouldAllBe(item => item.Kind != ToolContentKind.Image);
        }
        finally { Directory.Delete(root, true); }
    }

    private static DefaultToolSessionFactory CreateFactory() =>
        new(new ToolResultModelProjector(), new JsonSchemaCache(), NewTemporaryDirectory(), new LocalToolEnvironment());

    /// <summary>The scratch directory over the real file system, as these integration tests drive it.</summary>
    private static ChatTemporaryDirectory NewTemporaryDirectory() =>
        new(NullLogger<ChatTemporaryDirectory>.Instance, new SystemFileSystem(), new SystemPath());

    private sealed class Grants(params DirectoryGrantSpec[] grants) : IGrantSource
    {
        public IReadOnlyList<DirectoryGrantSpec> Load() => grants;
    }
}
