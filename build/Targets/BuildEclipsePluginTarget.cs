namespace Build.Targets;

using System.IO.Compression;
using System.Security.Cryptography;

internal sealed class BuildEclipsePluginTarget(IProcessRunner processRunner, IJdkLocator jdkLocator, IBuildPaths paths)
    : IBuildEclipsePluginTarget
{
    private static readonly string[] Runtimes = ["win-x64", "linux-x64", "osx-x64", "osx-arm64"];

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (jdkLocator.Find(17) is not { } jdk)
        {
            Console.Error.WriteLine("The Eclipse plugin requires JDK 17 or later. Install a compatible JDK and set JAVA_HOME to its directory.");
            return 1;
        }

        var staging = Directory.CreateTempSubdirectory("ai-client-eclipse-");
        try
        {
            var resources = Path.Combine(staging.FullName, "resources");
            foreach (var runtime in Runtimes)
            {
                var result = await BundleHostAsync(runtime, staging.FullName, resources, cancellationToken);
                if (result != 0) return result;
            }

            Console.WriteLine($"Building the Eclipse plugin with JDK {jdk.Version} at {jdk.Home}.");
            var environment = new Dictionary<string, string>
            {
                ["JAVA_HOME"] = jdk.Home,
                ["AI_ECLIPSE_HOST_RESOURCES"] = resources
            };
            string[] arguments = ["-B", "-ntp", "-f", "ide/eclipse/pom.xml",
                $"-DforceContextQualifier={DateTime.UtcNow:yyyyMMddHHmmss}", "verify"];
            var exitCode = OperatingSystem.IsWindows()
                ? await processRunner.RunAsync("Build Eclipse plugin", "cmd.exe", ["/d", "/c", "mvn.cmd", .. arguments], cancellationToken, environment)
                : await processRunner.RunAsync("Build Eclipse plugin", "mvn", arguments, cancellationToken, environment);
            if (exitCode != 0) return exitCode;

            var site = Path.Combine(paths.SolutionDirectory, "ide", "eclipse", "sites", "org.devteam.ai.site", "target");
            var archive = Directory.GetFiles(site, "org.devteam.ai.site-*.zip").Single();
            using var contents = ZipFile.OpenRead(archive);
            foreach (var runtime in Runtimes)
            {
                var fragment = contents.Entries.Single(entry =>
                    entry.FullName.StartsWith($"plugins/org.devteam.ai.host.{runtime}_", StringComparison.Ordinal));
                using var bundle = new ZipArchive(fragment.Open(), ZipArchiveMode.Read);
                if (bundle.GetEntry($"host/{runtime}.zip") is null)
                    throw new InvalidDataException($"The Eclipse update site is missing the Host payload for {runtime}.");
            }
            Console.WriteLine($"Update site: {Path.GetRelativePath(paths.SolutionDirectory, archive)}");
            return 0;
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    private async Task<int> BundleHostAsync(string runtime, string staging, string resources, CancellationToken cancellationToken)
    {
        var publishDirectory = Path.Combine(staging, runtime);
        var windows = runtime.StartsWith("win-", StringComparison.Ordinal);
        var publish = new List<string>
        {
            "publish", "src/AI.Host/AI.Host.csproj", "--nologo", "-c", "Release",
            "-r", runtime, "--self-contained", "--output", publishDirectory, "-p:PublishReadyToRun=false"
        };
        if (windows) publish.Add("-p:HostWindowsService=true");
        var result = await processRunner.RunAsync($"Publish Eclipse Host {runtime}", "dotnet", publish, cancellationToken);
        if (result != 0) return result;

        var extension = windows ? ".exe" : "";
        if (!File.Exists(Path.Combine(publishDirectory, $"AI.Host{extension}"))
            || !File.Exists(Path.Combine(publishDirectory, "mcp", $"AI.Mcp.BuiltIn{extension}"))
            || !File.Exists(Path.Combine(publishDirectory, "mcp", $"AI.Sandbox{extension}"))
            || !File.Exists(Path.Combine(publishDirectory, "wwwroot", "_framework", "blazor.webassembly.js")))
            throw new InvalidDataException($"Host publish for {runtime} is missing an executable or the Web interface.");

        var hostResources = Directory.CreateDirectory(Path.Combine(resources, $"org.devteam.ai.host.{runtime}", "host")).FullName;
        var payload = Path.Combine(hostResources, runtime + ".zip");
        ZipFile.CreateFromDirectory(publishDirectory, payload, CompressionLevel.Fastest, includeBaseDirectory: false);
        await using var stream = File.OpenRead(payload);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(hostResources, runtime + ".sha256"), Convert.ToHexStringLower(hash), cancellationToken);
        return 0;
    }
}
