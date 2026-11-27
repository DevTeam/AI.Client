namespace Build.Targets;

internal interface IJdkLocator
{
    JdkInstallation? Find(int minimumMajorVersion);
}

internal sealed record JdkInstallation(string Home, Version Version);
