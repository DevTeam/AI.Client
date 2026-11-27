namespace Build.Targets;

internal sealed class BuildEclipsePluginTarget(IProcessRunner processRunner, IJdkLocator jdkLocator) : IBuildEclipsePluginTarget
{
    public Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (jdkLocator.Find(17) is not { } jdk)
        {
            Console.Error.WriteLine("The Eclipse plugin requires JDK 17 or later. Install a compatible JDK and set JAVA_HOME to its directory.");
            return Task.FromResult(1);
        }

        Console.WriteLine($"Building the Eclipse plugin with JDK {jdk.Version} at {jdk.Home}.");
        var environment = new Dictionary<string, string> { ["JAVA_HOME"] = jdk.Home };
        string[] arguments = ["-B", "-ntp", "-f", "ide/eclipse/pom.xml", "verify"];
        // On Windows Maven is a batch launcher, so it needs a command interpreter.
        return OperatingSystem.IsWindows()
            ? processRunner.RunAsync("Build Eclipse plugin", "cmd.exe", ["/d", "/c", "mvn.cmd", .. arguments], cancellationToken, environment)
            : processRunner.RunAsync("Build Eclipse plugin", "mvn", arguments, cancellationToken, environment);
    }
}
