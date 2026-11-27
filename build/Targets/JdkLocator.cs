namespace Build.Targets;

internal sealed class JdkLocator : IJdkLocator
{
    private static readonly string[] HomeVariables = ["JAVA_HOME", "JAVA_HOME_17_X64", "JAVA_HOME_17_ARM64", "JDK_HOME"];
    private static readonly string[] WindowsJdkDirectories = ["Java", "Eclipse Adoptium", "Microsoft", "Azul Systems", "BellSoft", "Axiom"];

    public JdkInstallation? Find(int minimumMajorVersion)
    {
        foreach (var variable in HomeVariables)
        {
            if (ReadJdk(Environment.GetEnvironmentVariable(variable)) is { } jdk && jdk.Version.Major >= minimumMajorVersion)
                return jdk;
        }

        var fromPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var directory in fromPath)
        {
            if (FindFromPath(directory.Trim('"')) is { } jdk && jdk.Version.Major >= minimumMajorVersion)
                return jdk;
        }

        return InstallationDirectories().Select(ReadJdk).OfType<JdkInstallation>()
            .Where(jdk => jdk.Version.Major >= minimumMajorVersion)
            .OrderBy(jdk => jdk.Version.Major)
            .ThenByDescending(jdk => jdk.Version)
            .ThenBy(jdk => jdk.Home, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static string JavaExecutable => OperatingSystem.IsWindows() ? "java.exe" : "java";

    private static JdkInstallation? FindFromPath(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) return null;
        var executable = new FileInfo(Path.Combine(directory, JavaExecutable));
        if (!executable.Exists) return null;
        try
        {
            return ReadJdk(executable.Directory?.Parent?.FullName)
                ?? ReadJdk((executable.ResolveLinkTarget(returnFinalTarget: true) as FileInfo)?.Directory?.Parent?.FullName);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static IEnumerable<string> InstallationDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return WindowsJdkDirectories
                .SelectMany(vendor => ListDirectories(Path.Combine(programFiles, vendor)));
        }

        return OperatingSystem.IsMacOS()
            ? ListDirectories("/Library/Java/JavaVirtualMachines").Select(root => Path.Combine(root, "Contents", "Home"))
            : ListDirectories("/usr/lib/jvm");
    }

    private static IEnumerable<string> ListDirectories(string root) => Directory.Exists(root)
        ? Directory.EnumerateDirectories(root, "*", new EnumerationOptions { IgnoreInaccessible = true })
        : [];

    private static JdkInstallation? ReadJdk(string? home)
    {
        if (string.IsNullOrWhiteSpace(home)) return null;
        home = home.Trim().Trim('"');
        var javac = OperatingSystem.IsWindows() ? "javac.exe" : "javac";
        if (!File.Exists(Path.Combine(home, "bin", JavaExecutable)) || !File.Exists(Path.Combine(home, "bin", javac)))
            return null;

        const string versionKey = "JAVA_VERSION=";
        try
        {
            var versionLine = File.ReadLines(Path.Combine(home, "release"))
                .FirstOrDefault(line => line.StartsWith(versionKey, StringComparison.Ordinal));
            if (versionLine is null) return null;
            var version = versionLine[versionKey.Length..].Trim('"').Split('-', '+')[0];
            return Version.TryParse(version.Contains('.') ? version : version + ".0", out var parsed)
                ? new JdkInstallation(Path.GetFullPath(home), parsed)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
