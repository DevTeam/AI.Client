namespace AI.Host;

using System.Diagnostics;

internal sealed class HostProcess : IHostProcess
{
    public void StartInBackground(string? dataDirectory = null)
    {
        // The same executable in Host mode. If the service manager starts another one later, it
        // waits for this one to release the data directory instead of opening a second store.
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The Host executable path is unknown."))
        {
            WorkingDirectory = AppContext.BaseDirectory
        };
        // The Host outlives the process that starts it and must not hold that process's standard
        // streams: `acp` speaks the protocol on stdout, and an editor that started it waits for
        // those streams to close. On Windows, ShellExecute starts the Host without inheriting any
        // handle; elsewhere its streams are pipes this process lets go of at once, and a write to
        // them is ignored once they are closed.
        if (OperatingSystem.IsWindows())
        {
            start.UseShellExecute = true;
            start.WindowStyle = ProcessWindowStyle.Hidden;
        }
        else
        {
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
        }

        if (dataDirectory is null)
        {
            start.ArgumentList.Add("--public-web");
        }
        else
        {
            // The fixed public address belongs to the installed Host; another directory gets any port.
            start.ArgumentList.Add("--data-dir");
            start.ArgumentList.Add(dataDirectory);
            start.ArgumentList.Add("--serve-web");
            start.ArgumentList.Add("--urls");
            start.ArgumentList.Add("http://127.0.0.1:0");
        }

        using var process = Process.Start(start);
        if (process is null || start.UseShellExecute) return;
        process.StandardInput.Close();
        process.StandardOutput.Close();
        process.StandardError.Close();
    }
}
