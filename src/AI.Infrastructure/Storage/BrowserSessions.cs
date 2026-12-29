namespace AI.Infrastructure.Storage;

using AI.Application;
using AI.Application.Chats;
using AI.Contracts;
using System.Diagnostics;
using System.Text.Json;

public sealed class BrowserSessions(IUserStorageLocation storage, IChatService chats) : IBrowserSessions, IDisposable
{
    private readonly Dictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> turns = new();
    private readonly Dictionary<string, List<(DateTimeOffset At, Guid Id)>> pendingShots = new();
    private readonly SemaphoreSlim gate = new(1);
    // Worker commands are serialized. A viewer can still see a slow navigation while the gate is held.
    private sealed record Pending(string Path, Guid Project, Guid Session, string Action);
    private volatile Pending? pending;
    private int developmentPort;
    private int[] hostPorts = [];

    public bool Available => Environment.GetEnvironmentVariable("AI_BROWSER_ENABLED") != "0" &&
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))) &&
        Environment.UserInteractive;

    public void SetHostPorts(IEnumerable<int> ports)
    {
        var bound = ports.ToArray();
        hostPorts = bound;
        developmentPort = 0;
        if (bound.Length == 0 || bound.Contains(0)) return;
        var configured = Environment.GetEnvironmentVariable("AI_BROWSER_TEST_PORT");
        int port;
        if (configured is null)
        {
            // Pick once per Host so an app survives browser worker restarts.
            try
            {
                using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                probe.Start();
                port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            }
            catch (System.Net.Sockets.SocketException) { return; }
        }
        else if (!int.TryParse(configured, out port)) return;
        if (port is >= 1024 and <= 65535 && !bound.Contains(port))
            developmentPort = port;
    }

    public async Task<BrowserResult> ExecuteAsync(Guid project, Guid chat, Guid branch, BrowserCommand command,
        bool agent, CancellationToken token)
    {
        if (!Available)
            return new("Browser requires an enabled Host browser and Windows WebView2 or Linux WebKitGTK 4.1 with X11 or WPE WebKit 2.0 with Wayland.");
        var path = BranchDirectory(project, chat, branch);
        if (!agent && command.Action is "status" or "frame" && pending is { } operation &&
            operation.Path == path && operation.Project == project)
            return new(AgentSession: operation.Session, InProgress: operation.Action);
        if (OperatingSystem.IsWindows() && path.Length > 185) return new("Browser profile path too long. Use a shorter Host data directory.");
        await gate.WaitAsync(token);
        try
        {
            if (command.Action == "status" && !sessions.ContainsKey(path)) return new();
            if (await chats.GetHeaderAsync(project, chat, token) is not { } header ||
                (branch != chat && header.Branches?.Any(b => b.Id == branch) != true))
                return new("Unknown branch.");
            foreach (var pair in sessions.ToArray())
                if (pair.Value.Worker.HasExited || DateTime.UtcNow - pair.Value.Last > TimeSpan.FromMinutes(2))
                {
                    sessions.Remove(pair.Key);
                    pair.Value.Dispose();
                }
            if (!agent && command.Action == "turnSnapshot")
            {
                if (!Guid.TryParse(command.Text, out var reply)) return new("Invalid reply.");
                var message = await chats.GetReviewSourceAsync(project, chat, reply, token);
                if (message?.BrowserBranchId != branch) return new("Snapshot unavailable.");
                var prefix = Path.Combine(path, "turns", reply.ToString("N"));
                var files = new List<string>();
                if (File.Exists(prefix + ".json"))
                {
                    var ids = JsonSerializer.Deserialize<Guid[]>(await File.ReadAllTextAsync(prefix + ".json", token));
                    foreach (var id in ids ?? [])
                    {
                        var file = Path.Combine(path, "evidence", id.ToString("N") + ".jpg");
                        if (File.Exists(file)) files.Add(file);
                    }
                }
                // Older turns have only the final frame.
                if (File.Exists(prefix + ".jpg")) files.Add(prefix + ".jpg");
                var index = command.SnapshotIndex ?? files.Count - 1;
                if ((uint)index >= files.Count || new FileInfo(files[index]).Length > 1500000)
                    return new("Snapshot unavailable.");
                return new(Data: Convert.ToBase64String(await File.ReadAllBytesAsync(files[index], token)),
                    SnapshotCount: files.Count);
            }
            if (command.Action == "status")
            {
                if (!sessions.TryGetValue(path, out var live) || live.Lease != null) return new();
                return new(Paused: live.Paused, Capabilities: live.Capabilities, AgentSession: live.AgentSession);
            }
            var paused = Path.Combine(path, "paused");
            var journal = Path.Combine(path, "journal.json");
            if (command.Action == "activity")
            {
                if (!File.Exists(journal)) return new();
                var history = JsonSerializer.Deserialize<List<Entry>>(await File.ReadAllTextAsync(journal, token)) ?? [];
                return new(Activity: history.Where(entry => entry.Agent)
                    .Select((entry, i) => new BrowserActivity(i + 1, entry.At, true, entry.Action, false, entry.Site)).ToArray());
            }
            var recover = false;
            if (File.Exists(paused) && !sessions.ContainsKey(path))
            {
                // The worker is gone. Only an explicit handoff can reopen a paused profile.
                var marker = await File.ReadAllTextAsync(paused, token);
                var matching = command.ControlId is { } id && marker == id.ToString("N");
                if (matching && agent && command.Action is "cancelControl" or "finishControl")
                {
                    File.Delete(paused);
                    return new("Browser closed before control returned.");
                }
                recover = matching && !agent && command.Action == "take"
                    || agent && command.Action == "requestControl" && command.ControlId != null;
            }
            if (!recover && agent && command.Action is not ("finishControl" or "cancelControl") && File.Exists(paused))
                return new("Paused for manual control. Request browser control to reconnect.", Paused: true);
            if (!agent && command.Action is "snapshots" or "snapshot")
            {
                if (File.Exists(paused)) return new("Snapshots are unavailable during manual control.", Paused: true);
                var folder = Path.Combine(path, "evidence");
                if (command.Action == "snapshots")
                    return new(Data: Directory.Exists(folder)
                        ? JsonSerializer.Serialize(new DirectoryInfo(folder).EnumerateFiles("*.jpg")
                            .OrderByDescending(file => file.LastWriteTimeUtc).Take(20)
                            .Select(file => Path.GetFileNameWithoutExtension(file.Name))) : "[]");
                if (!Guid.TryParseExact(command.Text, "N", out var id)) return new("Invalid evidence ID.");
                var image = new FileInfo(Path.Combine(folder, id.ToString("N") + ".jpg"));
                if (!image.Exists || image.Length > 1500000) return new("Snapshot unavailable.");
                return new(Data: Convert.ToBase64String(await File.ReadAllBytesAsync(image.FullName, token)));
            }
            if (command.Action == "history")
                return new(Data: File.Exists(journal) ? await File.ReadAllTextAsync(journal, token) : "[]");
            if (!sessions.TryGetValue(path, out var session))
            {
                if (!recover && command.Action != "open") return new("Open the browser first.");
                if (sessions.Count >= 4) return new("Browser session limit reached.");
                var executable = Path.Combine(AppContext.BaseDirectory, "browser", OperatingSystem.IsWindows() ? "AI.Browser.exe" : "AI.Browser");
                if (!File.Exists(executable)) return new("Browser worker missing.");
                Directory.CreateDirectory(Path.Combine(path, "profile"));
                var saved = Path.Combine(path, "tabs.json");
                var restore = File.Exists(saved)
                    ? JsonSerializer.Deserialize<TabState>(await File.ReadAllTextAsync(saved, token)) : await ForkAsync(project, chat, branch, token);
                var start = new ProcessStartInfo(executable)
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                    UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--worker" }
                };
                // Do not pass Host provider keys, bridge credentials, profiler variables or
                // WebView2 overrides to a process that renders third-party content.
                start.Environment.Clear();
                foreach (var variable in new[]
                {
                    "SystemRoot", "WINDIR", "PATH", "TEMP", "TMP", "LOCALAPPDATA", "APPDATA",
                    "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData", "USERPROFILE",
                    "DOTNET_ROOT", "HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "DISPLAY",
                    "WAYLAND_DISPLAY", "XAUTHORITY", "XDG_RUNTIME_DIR", "XDG_DATA_DIRS", "DBUS_SESSION_BUS_ADDRESS"
                })
                    if (Environment.GetEnvironmentVariable(variable) is { } value)
                        start.Environment[variable] = value;
                var fixture = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") == "BrowserSmoke";
                var publicWeb = Environment.GetEnvironmentVariable("AI_BROWSER_PUBLIC_WEB") != "0";
                session = new Session(Process.Start(start)!) { Paused = File.Exists(paused) };
                if (recover)
                {
                    session.AgentSession = Guid.NewGuid();
                    session.Last = DateTime.UtcNow;
                    if (!agent) session.ControlId = command.ControlId;
                }
                sessions.Add(path, session);
                await session.Worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { version = 1, path, restore, developmentPort, hostPorts, publicWeb, fixture }));
            }

            if (agent && command.Action == "requestControl")
            {
                if (session.ControlId != null || session.Lease != null || session.AgentSession == null || command.ControlId == null)
                    return new("Browser control unavailable. Open the page first.");
                session.ControlId = command.ControlId;
                if (recover) await File.WriteAllTextAsync(paused, command.ControlId.Value.ToString("N"), token);
                session.Returned = false;
                session.Last = DateTime.UtcNow;
                return new();
            }
            if (agent && command.Action is "finishControl" or "cancelControl")
            {
                if (command.ControlId == null || command.ControlId != session.ControlId) return new("Control changed.");
                session.ControlId = null;
                if (command.Action == "finishControl" && session.Returned)
                {
                    session.Returned = false;
                    session.NeedsInspection = true;
                    session.Paused = false;
                    File.Delete(paused);
                    session.Record(false, "resume");
                    return new();
                }
                // Never expose a partially completed form to the next agent command.
                sessions.Remove(path);
                session.Dispose();
                File.Delete(paused);
                return new("Control cancelled.");
            }
            if (agent && session.ControlId != null) return new("Waiting for browser control.", Paused: true);
            if (!agent && command.ControlId != null && command.ControlId != session.ControlId)
                return new("This browser request has expired.");
            if (!agent && session.ControlId != null && command.Action != "frame" &&
                (command.ControlId != session.ControlId || session.Returned))
                return new("Control changed.");
            if (agent && session.Paused) return new("Paused for manual control.", Paused: true);
            if (agent && session.NeedsInspection && command.Action is "click" or "drag" or "fill" or "select" or "text" or "key" or "scroll")
                return new("Inspect the current page after manual control.");
            if (session.Lease != null && DateTime.UtcNow - session.Last > TimeSpan.FromSeconds(30))
                session.Lease = null;
            if (command.Action == "take" && session.Lease != null) return new("Another window has control.");
            if (command.Action == "take" && !agent && session.Lease == null)
            {
                session.Last = DateTime.UtcNow;
                await File.WriteAllTextAsync(paused, session.ControlId?.ToString("N") ?? "", token);
                session.Paused = true;
                session.Lease = Guid.NewGuid();
                session.Record(false, "take");
                return new(Lease: session.Lease, Paused: true);
            }
            if (!agent && command.ControlId != null && command.Action != "frame" && session.Lease == null)
                return new("Take control first.");
            if (command.Lease != session.Lease) return new("Control changed.", Paused: session.Paused);
            if (session.Paused && session.Lease == null && command.Action is not ("open" or "close"))
                return new("Paused. Take control to continue.", Paused: true);
            if (!agent && session.Lease == null && command.Action is "click" or "drag" or "fill" or "select" or "text" or "resume" or "selectTab" or "newTab" or "closeTab" or "navigate" or "back" or "forward" or "stop" or "reload" or "key" or "scroll" or "viewport")
                return new("Take control first.");
            if (command.Action == "evidence" && (session.Lease != null || session.HasInput))
                return new("Evidence is disabled during takeover and after typing. Reopen the browser to reset.");
            // A viewer still needs the worker while the agent is busy with other tools.
            // Status probes return above and do not keep an unwatched session alive.
            session.Last = DateTime.UtcNow;
            if (command.Action == "detach" && !agent && session.Lease != null)
            {
                session.Lease = null;
                return new(Paused: true);
            }
            if (command.Action == "resume" && !agent && session.ControlId != null)
            {
                session.Returned = true;
                session.Lease = null;
                return new();
            }
            if (command.Action == "resume" && !agent)
            {
                File.Delete(paused);
                session.Lease = null;
                session.Paused = false;
                session.NeedsInspection = true;
                session.Record(false, "resume");
            }
            else if (command.Action == "close" && !agent)
            {
                File.Delete(paused);
                sessions.Remove(path);
                session.Dispose();
                return new();
            }
            else
            {
                if (agent)
                {
                    turns[path] = DateTimeOffset.UtcNow;
                    session.AgentSession ??= Guid.NewGuid();
                    pending = new(path, project, session.AgentSession.Value, command.Action);
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                if (command.Action is "text" or "fill")
                {
                    // After typing, even masked captures are forbidden for this session.
                    if (agent && !session.HasInput && !session.Paused && session.Lease == null)
                        session.BeforeInput = (DateTimeOffset.UtcNow, await CaptureAsync(session, deadline.Token));
                    session.HasInput = true;
                }
                await session.Worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(command).AsMemory(), deadline.Token);
                var line = await session.Worker.StandardOutput.ReadLineAsync(deadline.Token);
                if (line == null) throw new EndOfStreamException();

                var result = JsonSerializer.Deserialize<BrowserResult>(line)!;
                if (result.Capabilities is { } capabilities && developmentPort > 0)
                    result = result with { Capabilities = capabilities with { DevelopmentOrigin = $"http://127.0.0.1:{developmentPort}" } };
                session.Capabilities ??= result.Capabilities;

                var origin = result.Origins?.GetValueOrDefault(result.ActiveTab ?? Guid.Empty);
                var site = Uri.TryCreate(origin, UriKind.Absolute, out var uri) ? uri.Host : null;
                var pointer = result.Error == null && command.Action is "click" or "drag" or "fill" or "select" or "scroll";
                if (pointer)
                    (session.X, session.Y) = command.Reference == null && command.Action != "drag" ? (command.X, command.Y) : (result.X, result.Y);
                if (command.Action is "open" or "tabs" or "inspect" or "read" or "diagnostics" or "evidence" or
                    "click" or "drag" or "fill" or "select" or "text" or "selectTab" or "newTab" or "closeTab" or
                    "navigate" or "back" or "forward" or "stop" or "reload" or "key" or "scroll" or "viewport")
                    session.Record(agent, command.Action, result.Error != null, site, pointer);
                if (result.Error == null && agent && command.Action == "inspect") session.NeedsInspection = false;
                if (command.Action == "evidence" && result.Data is { Length: > 0 and < 2000000 } data)
                {
                    var directory = Directory.CreateDirectory(Path.Combine(path, "evidence"));
                    if (directory.EnumerateFiles("*.jpg").Take(20).Count() >= 20)
                        return new("Snapshot limit reached.");
                    var id = Guid.NewGuid().ToString("N");
                    var bytes = Convert.FromBase64String(data);
                    await File.WriteAllBytesAsync(Path.Combine(directory.FullName, id + ".jpg"), bytes, token);
                    if (agent)
                    {
                        if (!pendingShots.TryGetValue(path, out var shots)) pendingShots[path] = shots = [];
                        shots.Add((DateTimeOffset.UtcNow, Guid.ParseExact(id, "N")));
                    }
                    result = result with { Data = id, Snapshot = agent && command.IncludeImage ? bytes : null };
                }
                else if (command.Action == "evidence") return new(result.Error ?? "Evidence unavailable.");
                if (result.Error == null && result.Tabs != null && result.ActiveTab is { } active &&
                    command.Action is "open" or "selectTab" or "newTab" or "closeTab" or "viewport" or "navigate" or "back" or "forward")
                {
                    var saved = Path.Combine(path, "tabs.json");
                    var state = new TabState(result.Tabs, active, result.Viewports, result.Origins);
                    await File.WriteAllTextAsync(saved + ".tmp", JsonSerializer.Serialize(state), token);
                    File.Move(saved + ".tmp", saved, true);
                }
                if (result.Error == null && (agent || command.Action is not ("click" or "text" or "key" or "fill" or "select" or "drag" or "scroll")) &&
                    command.Action is "inspect" or "read" or "tabs" or "diagnostics" or "evidence" or "open" or "click" or "drag" or "fill" or "select" or "text" or "selectTab" or "newTab" or "closeTab" or "navigate" or "back" or "forward" or "stop" or "reload" or "key" or "scroll" or "viewport")
                {
                    var entries = File.Exists(journal)
                        ? JsonSerializer.Deserialize<List<Entry>>(await File.ReadAllTextAsync(journal, token))! : [];
                    entries.Add(new Entry(DateTimeOffset.UtcNow, header.Branches?.FirstOrDefault(b => b.Id == branch)?.HeadMessageId,
                        agent, command.Action, result.ActiveTab?.ToString("N") ?? "fixture",
                        result.Tabs != null && result.ActiveTab is { } current ? new TabState(result.Tabs, current, result.Viewports, result.Origins) : null, site));
                    await File.WriteAllTextAsync(journal + ".tmp", JsonSerializer.Serialize(entries.TakeLast(256)), token);
                    File.Move(journal + ".tmp", journal, true);
                }
                return result with
                {
                    X = session.X, Y = session.Y, Paused = session.Paused,
                    AgentSession = session.AgentSession, LastAction = session.LastAction, Sequence = session.Sequence,
                    Activity = command.Action == "frame" && session.Sequence > command.AfterSequence
                        ? session.Activity.Where(item => item.Sequence > command.AfterSequence).ToArray() : null
                };
            }
            return new();
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception)
        {
            if (sessions.Remove(path, out var failed)) failed.Dispose();
            return new("Browser interrupted. Action outcome unknown. Reopen without replaying actions.");
        }
        finally { pending = null; gate.Release(); }
    }

    private static async Task<BrowserResult?> CaptureAsync(Session session, CancellationToken token)
    {
        await session.Worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new BrowserCommand("evidence")).AsMemory(), token);
        var line = await session.Worker.StandardOutput.ReadLineAsync(token);
        return line == null ? null : JsonSerializer.Deserialize<BrowserResult>(line);
    }

    public async Task<(bool Used, string? Site)> FinishTurnAsync(Guid project, Guid chat, Guid branch, Guid reply, DateTimeOffset started)
    {
        if (turns.IsEmpty) return (false, null);
        var path = BranchDirectory(project, chat, branch);
        if (!turns.TryRemove(path, out var last) || last < started) return (false, null);

        string? site = null;
        await gate.WaitAsync();
        try
        {
            // Keep only references to evidence saved during this turn, even if its worker has exited.
            if (pendingShots.Remove(path, out var shots))
            {
                var ids = shots.Where(item => item.At >= started).Select(item => item.Id).ToArray();
                if (ids.Length != 0)
                {
                    var folder = Directory.CreateDirectory(Path.Combine(path, "turns"));
                    var manifest = Path.Combine(folder.FullName, reply.ToString("N") + ".json");
                    await File.WriteAllTextAsync(manifest + ".tmp", JsonSerializer.Serialize(ids));
                    File.Move(manifest + ".tmp", manifest, true);
                }
            }
            if (!sessions.TryGetValue(path, out var session)) return (true, site);
            site = session.Activity.LastOrDefault()?.Site;
            session.AgentSession = null;
            session.Activity.Clear();
            session.Sequence = 0;
            session.LastAction = null;
            var beforeInput = session.BeforeInput;
            session.BeforeInput = null;
            if (session.Paused || session.Worker.HasExited) return (true, site);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var result = session.HasInput
                ? beforeInput is { } saved && saved.At >= started ? saved.Result : null
                : await CaptureAsync(session, timeout.Token);
            if (result?.ActiveTab is { } active)
                site = Uri.TryCreate(result.Origins?.GetValueOrDefault(active), UriKind.Absolute, out var uri) ? uri.Host : null;
            if (result is not
                { Error: null, Data: { Length: > 0 and < 2000000 } image }) return (true, site);
            var directory = Directory.CreateDirectory(Path.Combine(path, "turns"));
            var file = Path.Combine(directory.FullName, reply.ToString("N") + ".jpg");
            await File.WriteAllBytesAsync(file + ".tmp", Convert.FromBase64String(image));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or JsonException or
            UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            // Never consume an outstanding capture reply as the next command result.
            if (sessions.Remove(path, out var failed)) failed.Dispose();
            Trace.TraceWarning("Browser turn snapshot unavailable for {0}.", reply);
        }
        finally { gate.Release(); }
        return (true, site);
    }
    public void Dispose()
    {
        foreach (var session in sessions.Values) session.Dispose();
        gate.Dispose();
    }

    public async Task DeleteAsync(Guid project, Guid chat, Guid branch)
    {
        var path = BranchDirectory(project, chat, branch);
        await gate.WaitAsync();
        try
        {
            turns.TryRemove(path, out _);
            pendingShots.Remove(path);
            if (sessions.Remove(path, out var session)) session.Dispose();
            // WebView2 can retain file handles briefly after the worker exits.
            for (var attempt = 0; Directory.Exists(path); attempt++)
            {
                try { Directory.Delete(path, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (attempt >= 5)
                    {
                        Trace.TraceWarning("Browser profile cleanup incomplete for branch {0}.", branch);
                        break;
                    }
                    await Task.Delay(100 << attempt);
                }
            }
        }
        finally { pending = null; gate.Release(); }
    }

    private string BranchDirectory(Guid project, Guid chat, Guid branch)
    {
        // Leave room for WebView2 to append EBWebView and its own nested profile paths.
        var identity = System.Text.Encoding.ASCII.GetBytes($"{project:N}/{chat:N}/{branch:N}");
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity).AsSpan(0, 16));
        return Path.Combine(storage.RootDirectory, "browser", key);
    }

    private async Task<TabState?> ForkAsync(Guid project, Guid chat, Guid branch, CancellationToken token)
    {
        if (chat == branch || await chats.GetAsync(project, chat, token) is not { Branches: { } branches } details)
            return null;
        var messages = details.Messages.ToDictionary(m => m.Id);
        var ancestors = new HashSet<Guid>();
        var cutoff = DateTimeOffset.MaxValue;
        var visited = new HashSet<Guid>();
        while (visited.Add(branch) && branches.FirstOrDefault(b => b.Id == branch) is
               { ParentBranchId: { } parent, RootMessageId: { } root } && messages.TryGetValue(root, out var start))
        {
            if (start.CreatedAt < cutoff) cutoff = start.CreatedAt;
            var cursor = start.ParentId;
            if (visited.Count == 1)
            {
                while (cursor is { } id && ancestors.Add(id) && messages.TryGetValue(id, out var message))
                    cursor = message.ParentId;
            }
            var file = Path.Combine(BranchDirectory(project, chat, parent), "journal.json");
            if (File.Exists(file))
            {
                var entries = JsonSerializer.Deserialize<Entry[]>(await File.ReadAllTextAsync(file, token))!;
                var entry = entries.LastOrDefault(e => e.At < cutoff && e.State != null &&
                    (e.Head == null || ancestors.Contains(e.Head.Value)));
                if (entry?.State is { } state)
                {
                    // Only copy safe fixture descriptors. Never reuse handles, credentials or history.
                    var ids = state.Tabs.ToDictionary(id => id, _ => Guid.NewGuid());
                    return new TabState([.. state.Tabs.Select(id => ids[id])], ids[state.Active],
                        state.Viewports?.ToDictionary(pair => ids[pair.Key], pair => pair.Value),
                        state.Origins?.ToDictionary(pair => ids[pair.Key], pair => pair.Value));
                }
            }
            branch = parent;
        }
        return null;
    }
    private sealed record TabState(Guid[] Tabs, Guid Active, Dictionary<Guid, string>? Viewports,
        Dictionary<Guid, string>? Origins = null);

    private sealed record Entry(DateTimeOffset At, Guid? Head, bool Agent, string Action, string Tab, TabState? State = null, string? Site = null);

    private sealed class Session(Process worker) : IDisposable
    {
        public Process Worker { get; } = worker;
        public DateTime Last { get; set; }
        public Guid? Lease { get; set; }
        public Guid? ControlId { get; set; }
        public bool Returned { get; set; }
        public bool HasInput { get; set; }
        public (DateTimeOffset At, BrowserResult? Result)? BeforeInput { get; set; }
        public bool NeedsInspection { get; set; }
        public bool Paused { get; set; }
        public BrowserCapabilities? Capabilities { get; set; }
        public Guid? AgentSession { get; set; }
        public Queue<BrowserActivity> Activity { get; } = new();

        public void Record(bool agent, string action, bool failed = false, string? site = null, bool pointer = false)
        {
            LastAction = (agent ? "Agent" : "User") + " · " + action;
            Activity.Enqueue(new(++Sequence, DateTimeOffset.UtcNow, agent, action, failed, site, pointer ? X : null, pointer ? Y : null));
            if (Activity.Count > 256) Activity.Dequeue();
        }

        public string? LastAction { get; set; }
        public long Sequence { get; set; }
        public double X { get; set; }
        public double Y { get; set; }

        public void Dispose()
        {
            Worker.StandardInput.Close();
            if (!Worker.WaitForExit(1500)) Worker.Kill(true);
            Worker.Dispose();
        }
    }
}
