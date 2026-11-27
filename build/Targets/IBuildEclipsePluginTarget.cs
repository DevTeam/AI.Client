namespace Build.Targets;

internal interface IBuildEclipsePluginTarget
{
    Task<int> RunAsync(CancellationToken cancellationToken);
}
