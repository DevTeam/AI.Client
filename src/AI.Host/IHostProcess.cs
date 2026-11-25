namespace AI.Host;

/// <summary>Starts the background Host when it is installed but not running.</summary>
internal interface IHostProcess
{
    /// <summary>
    /// Starts the Host in the background. Without <paramref name="dataDirectory"/> it is the installed
    /// Host on its fixed address; with one, a Host for that directory on a port the system chooses,
    /// found through the address it publishes there.
    /// </summary>
    void StartInBackground(string? dataDirectory = null);
}
