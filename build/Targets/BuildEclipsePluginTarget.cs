namespace Build.Targets;

using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal sealed class BuildEclipsePluginTarget(IProcessRunner processRunner, IJdkLocator jdkLocator, IBuildPaths paths)
    : IBuildEclipsePluginTarget
{
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var runtime = (RuntimeInformation.ProcessArchitecture, OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), OperatingSystem.IsMacOS()) switch
        {
            (Architecture.X64, true, _, _) => "win-x64",
            (Architecture.X64, _, true, _) => "linux-x64",
            (Architecture.X64, _, _, true) => "osx-x64",
            (Architecture.Arm64, _, _, true) => "osx-arm64",
            _ => throw new PlatformNotSupportedException("The Eclipse plugin build supports Windows x64, Linux x64 and macOS x64 or arm64.")
        };
        if (jdkLocator.Find(17) is not { } jdk)
        {
            Console.Error.WriteLine("The Eclipse plugin requires JDK 17 or later. Install a compatible JDK and set JAVA_HOME to its directory.");
            return 1;
        }

        var staging = Directory.CreateTempSubdirectory("ai-client-eclipse-");
        try
        {
            var publishDirectory = Path.Combine(staging.FullName, "publish");
            var publish = new List<string>
            {
                "publish", "src/AI.Host/AI.Host.csproj", "--nologo", "-c", "Release",
                "-r", runtime, "--self-contained", "--output", publishDirectory
            };
            if (OperatingSystem.IsWindows()) publish.Add("-p:HostWindowsService=true");
            var result = await processRunner.RunAsync($"Publish Eclipse Host {runtime}", "dotnet", publish, cancellationToken);
            if (result != 0) return result;

            var extension = OperatingSystem.IsWindows() ? ".exe" : "";
            if (!File.Exists(Path.Combine(publishDirectory, $"AI.Host{extension}"))
                || !File.Exists(Path.Combine(publishDirectory, "mcp", $"AI.Mcp.BuiltIn{extension}"))
                || !File.Exists(Path.Combine(publishDirectory, "mcp", $"AI.Sandbox{extension}"))
                || !File.Exists(Path.Combine(publishDirectory, "wwwroot", "_framework", "blazor.webassembly.js")))
                throw new InvalidDataException($"Host publish for {runtime} is missing an executable or the Web interface.");

            var resources = Path.Combine(staging.FullName, "resources");
            var hostResources = Directory.CreateDirectory(Path.Combine(resources, "host")).FullName;
            var payload = Path.Combine(hostResources, runtime + ".zip");
            ZipFile.CreateFromDirectory(publishDirectory, payload, CompressionLevel.Fastest, includeBaseDirectory: false);
            await using (var stream = File.OpenRead(payload))
            {
                var hash = await SHA256.HashDataAsync(stream, cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(hostResources, runtime + ".sha256"), Convert.ToHexStringLower(hash), cancellationToken);
            }

            Console.WriteLine($"Building the Eclipse plugin for {runtime} with JDK {jdk.Version} at {jdk.Home}.");
            var environment = new Dictionary<string, string>
            {
                ["JAVA_HOME"] = jdk.Home,
                ["AI_ECLIPSE_HOST_RESOURCES"] = resources
            };
            string[] arguments = ["-B", "-ntp", "-f", "ide/eclipse/pom.xml",
                $"-Dai.host.runtime={runtime}", $"-DforceContextQualifier={DateTime.UtcNow:yyyyMMddHHmmss}-{runtime}", "verify"];
            // On Windows Maven is a batch launcher, so it needs a command interpreter.
            result = OperatingSystem.IsWindows()
                ? await processRunner.RunAsync("Build Eclipse plugin", "cmd.exe", ["/d", "/c", "mvn.cmd", .. arguments], cancellationToken, environment)
                : await processRunner.RunAsync("Build Eclipse plugin", "mvn", arguments, cancellationToken, environment);
            if (result != 0) return result;

            var site = Path.Combine(paths.SolutionDirectory, "ide", "eclipse", "sites", "org.devteam.ai.site", "target");
            var output = Directory.GetFiles(site, $"org.devteam.ai.site-*-{runtime}.zip").Single();
            Console.WriteLine($"Update site: {Path.GetRelativePath(paths.SolutionDirectory, output)}");
            return 0;
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }
}
