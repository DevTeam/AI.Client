namespace Build;

using Targets;
using System.CommandLine;

internal sealed class BuildApplication(
    string[] args,
    IBuildSolutionTarget buildSolutionTarget,
    IBuildEclipsePluginTarget buildEclipsePluginTarget,
    ITestSolutionTarget testSolutionTarget,
    IVerifyTarget verifyTarget,
    IPublishTarget publishTarget,
    IPublishDesktopTarget publishDesktopTarget,
    IPublishWebTarget publishWebTarget,
    IPackageReleaseTarget packageReleaseTarget,
    IRunTarget runTarget,
    IRunBothTarget runBothTarget,
    IRunDesktopTarget runDesktopTarget,
    IPrepareLocalAiTarget prepareLocalAiTarget,
    IProfileDesktopTarget profileDesktopTarget,
    IDesktopStartupMeasurementTarget desktopStartupMeasurementTarget,
    IReadmeTarget readmeTarget,
    IThirdPartyNoticesTarget thirdPartyNoticesTarget,
    IPrepareTextCorrectionTarget prepareTextCorrectionTarget,
    CancellationToken cancellationToken)
{
    public Task<int> RunAsync()
    {
        var root = new RootCommand("AI build automation");
        RegisterBuild(root);
        RegisterBuildEclipsePlugin(root);
        RegisterTest(root);
        RegisterTestAll(root);
        RegisterVerify(root);
        RegisterPublish(root);
        RegisterPublishDesktop(root);
        RegisterPublishWeb(root);
        RegisterPackageRelease(root);
        RegisterHost(root);
        RegisterLocalAi(root);
        RegisterProfileDesktop(root);
        RegisterMeasureDesktop(root);
        RegisterReadme(root);
        RegisterThirdPartyNotices(root);
        RegisterTextCorrection(root);
        return root.Parse(args).InvokeAsync();
    }

    private void RegisterBuild(RootCommand root)
    {
        var command = new Command("build", "Build the AI solution.");
        command.SetAction(_ => buildSolutionTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterBuildEclipsePlugin(RootCommand root)
    {
        var command = new Command("build-eclipse-plugin", "Build and test the Eclipse and 1C:EDT plugin and package its p2 update site.");
        command.SetAction(_ => buildEclipsePluginTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterReadme(RootCommand root)
    {
        var command = new Command("readme", "Generate README.md from its Razor template.");
        command.SetAction(_ => readmeTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterThirdPartyNotices(RootCommand root)
    {
        var check = new Option<bool>("--check") { Description = "Fail instead of writing when the file is out of date." };
        var command = new Command("third-party-notices",
            "Generate THIRD-PARTY-NOTICES.md from the packages the Host and Desktop ship.") { check };
        command.SetAction(parse => thirdPartyNoticesTarget.RunAsync(parse.GetValue(check), cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterTextCorrection(RootCommand root)
    {
        var command = new Command("prepare-text-correction", "Compile dictionary resources for layout correction.");
        command.SetAction(_ => prepareTextCorrectionTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterTest(RootCommand root)
    {
        var command = new Command("test", "Run the fast unit test suite.");
        command.SetAction(_ => testSolutionTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterTestAll(RootCommand root)
    {
        var command = new Command("test-all", "Run unit and integration tests.");
        command.SetAction(_ => testSolutionTarget.RunAllAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterVerify(RootCommand root)
    {
        var command = new Command("verify", "Build the solution and run the fast unit test suite.");
        command.SetAction(_ => verifyTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterPublishDesktop(RootCommand root)
    {
        var runtime = new Option<string>("--runtime")
        {
            Description = "Target platform: win-x64, win-arm64, osx-arm64, osx-x64, linux-x64 or linux-arm64.",
            DefaultValueFactory = _ => System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier
        };
        runtime.AcceptOnlyFromAmong("win-x64", "win-arm64", "osx-arm64", "osx-x64", "linux-x64", "linux-arm64");
        var output = new Option<string?>("--output")
        {
            Description = "Directory for the published desktop app. Defaults to artifacts/desktop/<runtime>."
        };
        var command = new Command("publish-desktop", "Publish the self-contained AI desktop app for one platform.");
        command.Options.Add(runtime);
        command.Options.Add(output);
        command.SetAction(parseResult =>
        {
            var target = parseResult.GetValue(runtime)!;
            return publishDesktopTarget.RunAsync(target,
                parseResult.GetValue(output) ?? Path.Combine("artifacts", "desktop", target), cancellationToken);
        });
        root.Subcommands.Add(command);
    }

    private void RegisterPublishWeb(RootCommand root)
    {
        var command = new Command("publish-web", "Prepare the public AI Web application for GitHub Pages.");
        command.SetAction(_ => publishWebTarget.RunAsync(cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterPackageRelease(RootCommand root)
    {
        var runtime = new Option<string>("--runtime") { Required = true };
        runtime.AcceptOnlyFromAmong("win-x64", "win-arm64", "osx-x64", "osx-arm64", "linux-x64", "linux-arm64");
        var version = new Option<string>("--version") { Required = true };
        var command = new Command("package-release", "Publish self-contained Host and Desktop installers for one runtime.");
        var localAi = new Option<bool>("--local-ai")
        {
            Description = "Also build Windows installers with the Local AI component (AI.<Product>-<runtime>-local-ai.exe)."
        };
        command.Options.Add(runtime);
        command.Options.Add(version);
        command.Options.Add(localAi);
        command.SetAction(parse => packageReleaseTarget.RunAsync(
            parse.GetValue(runtime)!, parse.GetValue(version)!, parse.GetValue(localAi), cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterPublish(RootCommand root)
    {
        var output = new Option<string>("--output")
        {
            Description = "Directory for the published Host application.",
            DefaultValueFactory = _ => "artifacts/publish"
        };
        var command = new Command("publish", "Publish the local AI Host application.");
        command.Options.Add(output);
        command.SetAction(parseResult => publishTarget.RunAsync(
            parseResult.GetValue(output)!,
            cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterHost(RootCommand root)
    {
        var localAi = new Option<bool>("--local-ai") { Description = "Prepare and enable local Qwen3.5 2B automatically." };
        // `host` is the legacy name for the run target. Renamed to `run` everywhere else, but kept
        // here as an alias so existing `.run` files and muscle memory continue to work until they
        // get updated.
        var hostCommand = new Command("host", "Alias for `run`. Publish AI.Host to artifacts/host/ and run it without blocking source-tree builds and tests.");
        hostCommand.Options.Add(localAi);
        hostCommand.SetAction(parse => runTarget.RunAsync(cancellationToken, parse.GetValue(localAi)));
        root.Subcommands.Add(hostCommand);

        var runCommand = new Command("run", "Publish AI.Host to artifacts/host/ and run it. The frontend is started separately (see AI Backend.run.xml).");
        var runLocalAi = new Option<bool>("--local-ai") { Description = "Prepare and enable local Qwen3.5 2B automatically." };
        runCommand.Options.Add(runLocalAi);
        runCommand.SetAction(parse => runTarget.RunAsync(cancellationToken, parse.GetValue(runLocalAi)));
        root.Subcommands.Add(runCommand);

        // `run-both` publishes and starts the host, waits for its API, then starts the web dev
        // server. The frontend runs in its own process on a different origin.
        var hostUrls = new Option<string?>("--host-urls")
        {
            Description = "Kestrel URLs forwarded to the host as the --urls argument.",
            DefaultValueFactory = _ => null
        };
        var webUrls = new Option<string?>("--web-urls")
        {
            Description = "URL for the Blazor WASM dev server.",
            DefaultValueFactory = _ => null
        };
        var corsOrigins = new Option<string?>("--cors-origins")
        {
            Description = "Comma-separated origins allowed by CORS. Forwarded as Cors__AllowedOrigins.",
            DefaultValueFactory = _ => null
        };
        var publicWeb = new Option<bool>("--public-web")
        {
            Description = "Run the Host as the installed one (--public-web) and the Web app as the published one, on http://localhost:52175, to debug browser pairing."
        };
        var environment = new Option<string?>("--environment")
        {
            Description = "ASPNETCORE_ENVIRONMENT for the host process.",
            DefaultValueFactory = _ => "Development"
        };
        var runBothCommand = new Command(
            "run-both",
            "Publish AI.Host, wait for its API, then run the web dev server. CORS is configured automatically.");
        runBothCommand.Options.Add(hostUrls);
        runBothCommand.Options.Add(webUrls);
        runBothCommand.Options.Add(corsOrigins);
        runBothCommand.Options.Add(environment);
        runBothCommand.Options.Add(publicWeb);
        var bothLocalAi = new Option<bool>("--local-ai") { Description = "Prepare and enable local Qwen3.5 2B automatically." };
        runBothCommand.Options.Add(bothLocalAi);
        runBothCommand.SetAction(parseResult => runBothTarget.RunAsync(
            new RunBothOptions(
                parseResult.GetValue(hostUrls),
                parseResult.GetValue(webUrls),
                parseResult.GetValue(corsOrigins),
                parseResult.GetValue(environment),
                parseResult.GetValue(publicWeb), parseResult.GetValue(bothLocalAi)),
            cancellationToken));
        root.Subcommands.Add(runBothCommand);
    }

    private void RegisterLocalAi(RootCommand root)
    {
        var runtime = new Option<string>("--runtime")
        {
            Description = "Target platform for the prepared local model package.",
            DefaultValueFactory = _ => System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier
        };
        runtime.AcceptOnlyFromAmong("win-x64", "win-arm64", "osx-x64", "osx-arm64", "linux-x64", "linux-arm64");
        var prepare = new Command("prepare-local-ai", "Download and verify the cached Qwen3.5 2B and llama.cpp package.");
        prepare.Options.Add(runtime);
        prepare.SetAction(async parse => { await prepareLocalAiTarget.RunAsync(parse.GetValue(runtime)!, cancellationToken); return 0; });
        root.Subcommands.Add(prepare);

        var localAi = new Option<bool>("--local-ai") { Description = "Prepare and enable local Qwen3.5 2B automatically." };
        var data = new Option<string?>("--data-dir") { Description = "Desktop data directory, relative to the solution or absolute." };
        var desktop = new Command("run-desktop", "Publish and run Desktop outside the source tree.");
        desktop.Options.Add(localAi);
        desktop.Options.Add(data);
        desktop.SetAction(parse => runDesktopTarget.RunAsync(parse.GetValue(data), parse.GetValue(localAi), cancellationToken));
        root.Subcommands.Add(desktop);
    }

    private void RegisterMeasureDesktop(RootCommand root)
    {
        var scenario = new Option<string>("--scenario")
        {
            Description = "embedded (no shared Host on 127.0.0.1:52173) or shared (a temporary Host on 127.0.0.1:52174 serves the UI).",
            DefaultValueFactory = _ => "embedded"
        };
        scenario.AcceptOnlyFromAmong("embedded", "shared");
        var dataDirectory = new Option<string?>("--data-dir")
        {
            Description = "Data directory to copy for every run. Defaults to AI_CLIENT_DATA_DIRECTORY, then to the local application data folder."
        };
        var runs = new Option<int>("--runs")
        {
            Description = "Measured runs per scenario; one warm-up run is always added and never counted.",
            DefaultValueFactory = _ => 3
        };
        var keepCopies = new Option<bool>("--keep-copies")
        {
            Description = "Keep the per-run data directory copies instead of deleting them after the report."
        };
        var command = new Command("measure-desktop",
            "Measure Desktop startup per scenario: one warm-up plus measured runs, median and min..max from the readiness marker.");
        command.Options.Add(scenario);
        command.Options.Add(dataDirectory);
        command.Options.Add(runs);
        command.Options.Add(keepCopies);
        command.SetAction(parse => desktopStartupMeasurementTarget.RunAsync(
            parse.GetValue(scenario)!, parse.GetValue(runs), parse.GetValue(dataDirectory)!, parse.GetValue(keepCopies), cancellationToken));
        root.Subcommands.Add(command);
    }

    private void RegisterProfileDesktop(RootCommand root)
    {
        var profiler = new Option<string>("--profiler")
        {
            Description = "Profiler: eventpipe (LLM-readable JSON), dottrace (Rider Sampling), or dottrace-timeline (Rider Timeline).",
            DefaultValueFactory = _ => "eventpipe"
        };
        profiler.AcceptOnlyFromAmong("eventpipe", "dottrace", "dottrace-timeline");
        var dataDirectory = new Option<string?>("--data-dir")
        {
            Description = "Optional Desktop data directory, forwarded to the application."
        };
        var command = new Command("profile-desktop", "Publish and profile AI.Desktop from startup into .trace/.");
        command.Options.Add(profiler);
        command.Options.Add(dataDirectory);
        command.SetAction(parse => profileDesktopTarget.RunAsync(
            parse.GetValue(profiler)!, parse.GetValue(dataDirectory), cancellationToken));
        root.Subcommands.Add(command);
    }
}
