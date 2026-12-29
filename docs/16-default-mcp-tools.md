# Default MCP tools

## Composition

The built-in server ships 26 tools. `process_run` is the default command runner and uses the Host
user's permissions; its default policy is `Ask`. `process_run_sandboxed` explicitly confines a
command to session grants and defaults to `Allow`, as does sandboxed `cs_run`. Local file and
archive reads, searches, directory-grant listing, `trigger_wait`, `process_wait` and `process_stop`
also default to `Allow`. File changes and network `fetch` default to `Ask`. Unknown tools default
to `Ask`. Saved global, project and chat policies and command rules take precedence.

In addition, the Host ships a second built-in server — [App tools](17-app-tools.md) with five tools over the application's own data.

| Tool | Purpose | Required capability grant |
|---|---|---|
| `process_run` | default runner: launch a program with the Host user's permissions and return completion or a managed process handle | — (tool policy and command rules apply) |
| `process_run_sandboxed` | explicitly launch a program in the [sandbox](38-process-sandbox.md); same arguments as `process_run` | — (the sandbox confines it to the grants) |
| `process_wait` | wait for an owned process and page its output without restarting it | — (current MCP session only) |
| `process_stop` | stop an owned process tree and return its partial result | — (current MCP session only) |
| `cs_run` | compile and run a C# script in a disposable worker process | — (the [sandbox](38-process-sandbox.md) confines it to the grants) |
| `trigger_wait` | wait for a time, file, or process condition during the current chat run | `read` for file paths |
| `fetch` | download an http/https URL as Markdown | — (network) |
| `list_allowed_directories` | enumerate the current session's directory grants | — |
| `read_text_file` | read a text file, `head`/`tail` or `offset`/`limit` line ranges | `read` |
| `read_multiple_files` | batch read up to 32 files | `read` |
| `read_image_file` | read an image and return the picture itself as an image block | `read` |
| `list_directory` | direct children of a directory | `read` |
| `directory_tree` | flat directory tree walk | `read` |
| `search_files` | glob-pattern search | `read` |
| `grep_files` | substring or regex search in file contents | `read` |
| `get_file_info` | metadata without reading the contents | `read` |
| `write_file` | create or fully overwrite a file | `write` |
| `create_directory` | create a directory with parents | `write` |
| `edit_file` | targeted replacements with `dryRun` | `edit` |
| `move_file` | move and rename | `delete` for source, `write` for destination |
| `delete_file` | delete a file | `delete` |
| `delete_directory` | delete a directory; non-empty only with `recursive` | `delete` |
| `zip_list` | list archive entries, optional glob `pattern` | `read` |
| `zip_read` | read one archive entry as text | `read` |
| `zip_extract` | unpack entries into a destination directory | `read` for the archive, `write` for the destination |
| `zip_create` | pack files and directories into a new archive | `read` for the sources, `write` for the archive |

The following reference servers from `modelcontextprotocol/servers` are intentionally not adopted: `git` (12 tools are covered by `process_run`), `memory` (9 tools — a separate product decision about memory architecture), `sequentialthinking`, `time`, the deprecated `read_file`, as well as `list_directory_with_sizes` as excessive for the current scenarios. `read_media_file` is covered by `read_image_file`, which is narrower: it accepts only the image formats the Host can store and always returns the bytes rather than a choice between text and base64.

## Usage

The Host automatically registers `Default tools` with a stable ID. The built-in server ships with the application in the `mcp` directory and runs over stdio. By default it is enabled with the `Ask` policy, but it is not transmitted to the model and is not started until it is explicitly discovered and enabled in a specific project's settings.

1. Select a connection that supports function calling in Chat Completions.
2. In the chat, ask the model to run a program with a working directory, for example: `Run dotnet --info in C:\Projects\DevTeam\AI`.
3. Review the program, arguments, directory, and timeout in the confirmation card. Click `Allow once` or `Deny`.
4. The call, its result, and the model's final response appear in history. The chat's stop button cancels a pending confirmation or an in-flight execution.

In project settings, the `Discover tools` button retrieves the tool descriptor through a real MCP `tools/list`. After discovery, `Ask`, `Allow`, `Deny`, the call count, and the timeout are available. Saving uses the existing project settings revision. A schema hash change uses the current default for a known built-in tool. Existing saved decisions remain in place; the global tool list offers `Use defaults` to apply the current defaults to the filtered built-in tools.

The global server policy and the project policy apply together: any `Deny` forbids execution; auto-execution requires `Allow` at both levels. Disabling the server also forbids calls. The policy is re-checked after confirmation, immediately before execution.

## process_run

Input:

```json
{
  "executable": "dotnet",
  "arguments": ["--info"],
  "workingDirectory": "C:\\Projects\\DevTeam\\AI",
  "timeoutMs": 600000
}
```

`workingDirectory` is optional; omitting it inherits the server's working directory. It does not confine ordinary `process_run`. Arguments are passed as separate array elements; there is no implicit command shell. For a script, the shell is specified explicitly, for example `powershell.exe` with `-NoProfile`, `-NonInteractive`, `-Command`. Interactive stdin is closed.

The structured result contains `exitCode`, `stdout`, `stderr`, `durationMs`, `timedOut`, `truncated`, `error`, `limitExceeded` and `sandbox` (the OS mechanism that confined the run, or `null` for `process_run`). A non-zero exit code is recorded as the process result with MCP `isError` rather than being swallowed by an exception. Each response contains at most 32768 original bytes per stream; full output is drained to byte log files rather than discarded. Streams are read as bytes and decoded as UTF-8 when they are valid UTF-8, otherwise in the OEM code page of the user's locale, which is what `cmd` and Windows PowerShell write when redirected; a cut at the byte limit drops a split final character before that judgement. Decoding everything in the console code page turned the UTF-8 that most tools write into mojibake for every non-Latin character, and the model then spent steps working around its own tool output. The child environment also sets `PYTHONUTF8=1` and `PYTHONIOENCODING=utf-8`, so Python writes UTF-8 rather than the ANSI code page.

Limits: up to 256 arguments, up to 2097152 characters of arguments JSON on the Host side (`ToolCallLimits.ArgumentCharacters`, shared with the stream parser and set above the largest content any tool accepts, so a call its schema allows is never refused after the model has spent minutes generating it), up to 56535 calls of a single tool per run by default, a default timeout of 600 seconds and a configurable maximum of 86400 seconds per process, and no practical ceiling on the agent loop (its own deadline is set to the longest delay a timer accepts, about 49 days), excluding time waiting for a person. There is no separate model-iteration limit; the number of parallel `tool_calls` in a single assistant message is capped at 1024. Tool policies inherit chat -> project -> global, with an allowed timeout range of 1..86400 seconds. Saved shorter timeouts remain in effect.

For `process_run`, `process_run_sandboxed` and `cs_run`, `timeoutMs` accepts 1..86400000 milliseconds and defaults to 600000. Omit it to use the effective tool policy; an explicit value can shorten the run but cannot exceed that policy. The Host passes the effective run timeout to the server before confirmation. Other tools use the policy as a silence timeout renewed by progress, subject to their own internal limits. `fetch` retains its 30-second HTTP timeout, and `app_runs` accepts a wait window of up to 3600 seconds.

### Managed process continuation

Both `process_run` and `process_run_sandboxed` accept `waitTimeoutMs` (0..60000 ms,
default 10000). This controls how long the tool call waits, independently of `timeoutMs`,
which remains the hard deadline bounded by policy. Waiting never widens the original sandbox,
resource limits or permissions; unrestricted execution still needs its original launch approval.

A response with `status: "running"`, `processId` and no `exitCode` is successful delivery of
an active handle, not successful verification. Prefer `trigger_wait` with type `process_completed`,
`processSessionId` set to that handle, and the previous `stdoutOffset` and `stderrOffset` for a
single longer completion wait. Its `processResult` contains the terminal status, exit code and
new output. Use `process_wait` for intermediate output or when triggers are unavailable.
Its default wait is 60000 ms; 0 snapshots
status and output immediately. Expiry returns `running` without killing or restarting anything.
Offsets count original bytes, start at 0 and can replay earlier output. `hasMoreOutput` means
unread bytes remain, including after process completion; use zero-duration waits to page them.
Each stream returns at most 32768 bytes, decoded as described above.

`stdoutPath` and `stderrPath` name full byte logs in the chat's temporary directory (the OS
temporary directory for standalone sessions without one). They preserve the program's original
encoding and remain after completion or shutdown until temporary-directory cleanup. Prefer UTF-8
program output when reading with the file tools. The session retains up to 128 recent process
handles, evicting the oldest completed ones when necessary, and accepts at most 16 live processes.
Log files are not removed when a handle is evicted.

Terminal states are `completed`, `failed`, `timed_out` and `stopped`. A nonzero exit is
`completed` with that exit code and MCP `isError`; it is not a successful test run. A hard
deadline kills the tree and reports `timed_out`. `process_stop` accepts only an opaque handle
issued by this session, never an OS PID; it stops either launch variant's tree and returns
`stopped` with partial output. Repeating it on a finished handle leaves the result unchanged.
Only stop work within the user's authorized task; termination does not undo partial effects.

Cancelling `process_wait` ends only that wait; a new user message can also end it early.
Cancelling the initial launch call before its handle is delivered stops the owned process.
Closing the MCP session, including chat run shutdown, stops remaining trees. Handles cannot
be resumed by a new session. The model must finish waiting before claiming verification;
it must not restart or split tests merely because a wait expired or the output is quiet.

### Resource limits

Every process tree started by `process_run` or `process_run_sandboxed`, and the disposable worker of `cs_run`, runs within resource limits (`ChildProcessLimits` and `ChildProcessJob` in `AI.Sandbox`, applied by its `IProcessLauncher` together with the deadline and, except for `process_run`, the [sandbox](38-process-sandbox.md)). Two of them are call parameters, so the model can raise them for a program that legitimately needs more:

| Parameter | Default | Allowed | Meaning |
| --- | --- | --- | --- |
| `memoryLimitMb` | half of physical memory, at most 8192 | 256 .. three quarters of physical memory | committed memory of the whole tree |
| `processLimit` | 256 | 1..1024 | processes alive at once in the tree, the started program included |

Memory is sized from the machine's physical memory rather than from what is free when the call starts, so the same command does not pass or fail depending on what else happens to run. A value outside the allowed range is refused with the range in the error rather than clamped. The tool descriptions state this machine's default and maximum, and the input schema states the static bounds.

The rest is fixed: the tree may use at most 75% of the machine's CPU time (a hard cap), and its processes run at below-normal priority so the Host and the desktop stay responsive.

On Windows the limits are enforced by a Job Object. A refused allocation or process start fails inside the program, which decides on its own whether that ends it; the job reports which limit it enforced through a completion port, and the result carries it as `limitExceeded` (`memory` or `processes`, otherwise `null`). A .NET program, the `cs_run` worker included, sizes its managed heap from the job's memory limit and usually throws `OutOfMemoryException` before the job refuses anything; `cs_run` reports such a run as `limitExceeded: memory` as well. On Linux and macOS only the priority is lowered: memory, process and CPU limits are not applied, and `limitExceeded` is always `null`. On Windows the program is created inside its job (`CreateProcess` with a job list, suspended until it is in place), so nothing it starts, not even a child started the moment it runs, escapes the limits or the kill. `Process.Start` could only put a running program in its job afterwards, and a child started in between escaped both.

## cs_run

`cs_run` compiles and runs a C# script with Roslyn scripting. The code is the body of a script: top-level statements, `using` directives and a last expression without a semicolon, whose value comes back as `returnValue`. Data goes in through `arguments` (`Args`) and `globals` (`Globals`, raw JSON elements), not into the code. The result carries `success`, `returnValue`, `returnType`, `variables`, `stdout`, `stderr`, `diagnostics`, `durationMs`, `timedOut`, `truncated`, `error`, `limitExceeded` and `sandbox`.

Each script runs in a worker process of its own: the server executable started with `--script-worker`, which reads one request on standard input and writes one result. A blocking script cannot hold the server past its deadline, and one script leaves nothing behind for the next. The worker is bounded like a `process_run` tree: resource limits, deadline and sandbox.

Starting .NET, loading Roslyn and compiling cost about 1.4 seconds per call when every call started its worker cold. `ScriptWorkers` keeps one worker started ahead of the next call: after a script finishes, the next worker starts, loads the references, compiles and runs a trivial script, and waits for its request. The next call only compiles its own script: about 0.3 seconds from call to result instead of 1.7 to 2.1 seconds for the first call of a session (measured on Windows, with and without the sandbox). The spare uses the default limits; a call that asks for other limits gets a cold worker of its own. A release built for one runtime publishes the server ReadyToRun, which takes about 40% off a cold worker.

## trigger_wait

`trigger_wait` waits for the first of one to eight conditions during the current chat run. It does
not register a persistent trigger; stopping the run cancels the wait and disposes its observers.
The result is `triggered` with a zero-based `conditionIndex`, or `timeout`. Cancellation of the
chat run cancels the call. `timeoutMs` accepts 1..86400000 and is capped by the effective tool
policy, like `process_run`. Every result carries the `timeoutMs` the wait actually used and an
`observed` array with the last state read for each condition, including on a timeout, so a missing
file is distinguishable from a process whose metrics could not be read.

While it waits, the call reports `notifications/progress` about once a second: elapsed
milliseconds as the value, the wait's limit as the total, and a message naming what it is waiting
for. That keeps the tool card live and keeps the Host's silence timer from treating a long wait as
a hung call.

Conditions use `type` and type-specific fields:

| Type | Required fields | Meaning |
| --- | --- | --- |
| `delay` | `afterMs` | Elapsed time reaches the interval. |
| `file_exists`, `file_missing`, `file_changed` | `path` | File state or a change after observation starts. The absolute path needs a read grant. |
| `file_contains` | `path`, `pattern` | The file's text carries the pattern, whether it already did when the wait started or the writer adds it. `regex` and `ignoreCase` are optional. |
| `file_idle` | `path`, `quietMs` | The file has not changed for `quietMs` (1..86400000): the quiet period restarts on every observed change, so a stream that keeps growing never satisfies it. |
| `directory_idle` | `path`, `quietMs`, optional `depth` | No entry inside the directory has been created, removed, renamed or written for `quietMs` (1..86400000). Entry count and the newest write time are re-read each poll alongside the platform notification, so a build that keeps writing never satisfies it. `depth` (1..32, 1 by default) says how many levels below the directory are counted: at 1 a subdirectory is one entry whose own contents are not watched, at 2 the entries inside it count too. The platform notification stays one-level whatever the depth, so a deeper change is noticed at the polling interval rather than instantly. The directory must exist when the wait starts, and a directory removed during the wait reports `error` rather than triggering. |
| `process_exit` | `processId` | The named process exits. It must exist when observation starts. It is woken by the platform's exit notification rather than by the polling interval. |
| `process_completed` | `processSessionId` | A managed `process_run` or `process_run_sandboxed` execution finishes, including output draining. The string handle must belong to this MCP session; an already finished execution matches immediately. |
| `process_output_contains` | `processSessionId`, `pattern` | The output a managed execution printed after the given offsets carries the pattern. `regex` and `ignoreCase` are optional. |
| `process_cpu_below`, `process_cpu_above` | `processId`, `cpuPercent` | Sampled CPU usage crosses a 0..100 percent threshold, normalized across logical processors. |
| `process_memory_below`, `process_memory_above` | `processId`, `memoryBytes` | The named process's working set crosses a byte threshold. |

A condition is refused when it carries a field its type does not read: `stableForMs` on
`process_exit`, `cpuPercent` on `file_exists` and the like. Silently ignoring the field would turn a
misnamed `stableMs` into an immediate change and a threshold that nothing ever compares, and the
error names the condition index, its type and the fields it does take.

The two text conditions share one reading rule. A `pattern` is a plain substring unless `regex`
is set, `ignoreCase` widens either form, and a regular expression is compiled with a one-second
match limit so a pattern that backtracks cannot hold the wait. Invalid expressions are refused with
the condition index rather than failing once per poll. A file is read from its end, at most its last
256 KiB, which is both where the newest lines are and the only part worth paying for: a log that grew
to a gigabyte is not re-read whole on every poll. Managed output is read as pages through
`process_wait`'s own contract, and a short tail of the previous page is prepended so a pattern
written across a page boundary still matches. `observed` carries `matched` for these conditions,
plus `searchedBytes` (how much text was actually examined) and `olderTextUnsearched` (whether text
older than the window was never read, because the file is longer than it or the condition started
from a nonzero output offset). A miss with `olderTextUnsearched` means the pattern may sit outside
what was read, which is not the same as the pattern never having been written; a managed execution
that finished without printing the pattern says so in its `error` instead of leaving a bare timeout.

The two idle conditions say how far they had come. `observed` carries `idleMs` (how long the current
silence has lasted) beside the fields the file ones always report, so a timeout reads as "quiet for
400 ms of the 60000 asked for" instead of leaving a writer that never stopped indistinguishable from
one that had nearly settled. `directory_idle` also reports `entries` (what its last walk counted) and
`depth` (how many levels that count covered), and its `lastWriteTime` is the newest write among those
entries: a directory has no length of its own, so its size and the freshness of what it holds are the
two numbers that say whether it is still moving. A directory with no entries has no newest write and
reports `lastWriteTime` as null rather than a placeholder date.

The two network conditions answer the "is it up yet" question a shell loop is usually written for.
`port_open` takes `port` as `host:port` and considers it open once a TCP connection is accepted;
the probe sends nothing, so a listening server learns only that something connected. `http_ready`
takes `url` and optional `statusCode` and polls with the same bounded fetch, except that it never
follows a redirect: a local page could otherwise hand the request to a public host the condition was
refused for, so a redirect is reported as the status it is. `observed` reports the last
`statusCode`, so a timeout that saw 503 reads differently from one that reached nothing. Both accept
loopback addresses only: the tool is allowed by default, so a condition that reached any host would
be a port scanner nobody approved, and a condition naming a public host is refused with a
validation error instead of a failed connection. A redirect to a public host is refused for the
same reason at the point the condition is checked. Neither condition runs on a clock of its own: an
attempt takes what is left of `timeoutMs`, so a fetch whose own limit is thirty seconds cannot make
a wait asked for half of one answer half a minute later.

`stableForMs` (0..86400000) can require a file or metric condition to remain true before it fires;
`process_exit` and `process_completed` do not take it. A wait that a person's new message ends is not
reported as a failure: the turn stops the call and writes the answer itself, because the client stops
waiting for the reply the moment it cancels its own token, and MCP delivers the cancellation of a
request already being answered as a notification the handler has stopped watching. The written answer
still matches the declared schema — `outcome: "interrupted"`, the request to read that message and the
wait's timing — with `observed` left out, since every condition's last state lived in the cancelled call
and an invented one would be worse than none. A stopped run still cancels the call outright, so a
cancelled turn is never told its tool answered. File and directory observation combine
platform notifications with a bounded periodic check so a missed notification does not leave the
call waiting indefinitely. All conditions that look into the same directory share one watcher and
differ only in their subscriptions, so eight conditions no longer cost eight buffers and eight
overflow risks. The result reports `watcherOverflow` if a watcher reported an error. Process observation
reads only the named PID; it neither enumerates processes nor stops them, and it compares the
process start time with the one bound at the start of the wait, so a reused PID is reported as
exited instead of having a stranger's memory read as the finished process's.

For `process_completed`, pass the launch result's string `processId` as `processSessionId`,
not as the numeric OS `processId`. Optional `stdoutOffset` and `stderrOffset` select new output
(default 0). The trigger result includes `processResult`, with the same status, exit code,
output pagination and log paths as `process_wait`. Any terminal status fires the condition;
`triggered` does not imply the command succeeded. Use `process_wait` with `waitTimeoutMs: 0`
if `processResult.hasMoreOutput` is true. `stableForMs` is not supported for this condition.
Completion wakes the waiter directly, without repeated tool calls or OS PID polling.
Timeout, a different condition winning, and cancellation release the observer without stopping
the process or extending its original deadline. Session shutdown still stops owned processes.
This observes the active run only; it does not persist a subscription or start an inactive chat.

```json
{
  "conditions": [
    { "type": "process_completed", "processSessionId": "<process_run processId>", "stdoutOffset": 0, "stderrOffset": 0 }
  ],
  "timeoutMs": 600000
}
```

## FileSystem tools

Project directory grants are passed to the server when the session is opened through the environment variable `AI_CLIENT_DIRECTORY_GRANTS` as JSON: `[{"root":"C:\\Projects\\Demo","recursive":true,"capabilities":["read","write","edit","delete"]}]`. For a chat run, the Host also creates a private chat directory under the current user's OS temporary directory and adds a recursive `read, write, edit, delete` grant for it. All branches of the chat share that directory, and deleting the chat or project removes it. Outside tool sessions, the application treats the project's whole scratch space (`<temp>/AI.Client-<user>/<project>/`) as read and write for that project without a stored grant, so file links, the file preview panel, attachments and Undo open files the tools wrote there; another project's scratch space stays closed, and the two levels the application creates count only while neither is a link. The UI shows that space as the `Chat files` row of composer's folder popover and marks links into it with a clock ([UX decisions](12-ux-decisions.md#chat-files-the-scratch-space-shown-as-temporary-2026-10-13)). Capability names match the `ToolNames` in `DirectoryGrant` written by the UI: `Read only` yields `read`, `Read/write` yields `read, write, edit, delete`.

`list_allowed_directories` labels each entry with `purpose: "project"` or `purpose: "chatTemporary"`. The tool description tells the model to use the chat directory for intermediate files and large output inspected in parts, and to keep durable results elsewhere.

A missing variable, an empty list, and unreadable JSON all mean no access: every FileSystem tool returns an error, and `list_allowed_directories` returns an empty list. Tool discovery and sessions without a chat receive no automatic temporary grant. This is fail-closed by default, including for `GET /api/mcp/default/tools`, where grants are not passed.

Path check in `PathGuard`:

- the path must be absolute, otherwise the Host rejects the arguments before confirmation; the `path`, `paths`, `source`, `destination`, and `workingDirectory` properties are canonicalized on the Host side so the user and the server see the same path;
- `Path.GetFullPath` removes `..` and `.`;
- every existing component of the path is checked for being a reparse point and replaced with its final target, so a symlink or junction inside a grant does not escape it;
- comparison against the grant root is case-insensitive on Windows; a non-recursive grant only allows direct children;
- the grant root is canonicalized the same way when the server starts.

Result limits: 51200 characters per `read_text_file` call, whole or ranged, 32 files and 262144 characters per `read_multiple_files`, 15 MB per `read_image_file`, 5000 entries per `list_directory`, 20000 entries and 32 levels per `directory_tree`, 1000 matches and 200000 visited entries per `search_files`, 1000 matches, 5000 read files, and 131072 characters per `grep_files`, 64 replacements per `edit_file`; its diff keeps the first and last 12 lines of a longer replaced or inserted side and replaces the middle with an `@@ N added lines not shown @@` line, because the call already carries that text and echoing it back would double it in the context. Directory links are enumerated but not expanded during the walk. `move_file` does not overwrite an existing destination. `delete_file` deletes only a file, `delete_directory` only a directory: each tool refuses the other kind of path and names the suitable one. Without `recursive`, a non-empty directory is not removed, so a call that did not request recursion cannot wipe more than the named directory. Both tools declare `destructive = true` and `idempotent = false`: a repeat call on an already removed path returns `deleted: false` with an error.

`read_text_file` with `offset` (a 1-based line) and an optional `limit` returns that range of lines
joined by LF; `firstLine` and `lineCount` say which lines came back, `truncated` that the character limit cut
the requested lines short (reaching `limit`, `head` or `tail` is not a cut, even when the file goes on:
reported as one, it made workers re-read a range they already had in full), and an
`offset` past the end is an error naming the file's line count. A `limit` alone reads from the first
line. A large file is read in parts this way instead of whole. `read_text_file` without `head`, `tail` or `offset` returns the file from its start, at most 2000 lines and 51200 characters, ending after a whole line, and a range is limited to the same 51200 characters; when it is cut, `truncated` is set and `totalLines` gives the file's line count, so the model continues with `offset` instead of having the whole file in its context for the rest of the run. A file that is not cut comes back verbatim, including the trailing newline, so the result can be written back without distortion, with one exception: when every line break is CRLF, the content comes back with LF and `lineEndings: "CRLF"` (as in `read_multiple_files`), because each escaped CRLF costs the model extra characters and usually a token on every line. `write_file` puts CRLF back when LF content overwrites a file whose line breaks are CRLF. A file with mixed line breaks is returned unchanged. `edit_file` compares text in normalized LF form and preserves the file's original newline style; every `oldText` must occur exactly once, otherwise no replacement is applied.

`search_files`, `grep_files` and `directory_tree` return paths relative to `path` (for `grep_files`, when `path` is a directory): the same absolute prefix on every entry was most of a large result. With `excludeDefaults` (the default) they also skip what the Git repository ignores, as ripgrep does: the repository's `info/exclude` (through `commondir` for a linked worktree), the `.gitignore` of every directory from the repository root down to `path`, and each directory's own as the walk enters it, read only when its listing has one. The last matching rule wins, `!` re-includes, a trailing `/` matches directories only and a pattern with a slash is anchored to its file's directory; the global excludes file is not read, and nothing is applied outside a repository. `excludeDefaults: false` lists everything.

The model sees each successful result as its structured content without null-valued properties (`ToolResultModelProjector`), so optional fields such as a directory's `size` are not repeated on every entry.

Not implemented: `IncludePatterns`/`ExcludePatterns` from the `DirectoryGrant` model.

## read_image_file

A file attached to a chat by path reaches the model as text — a name, a size, a media type — so a multimodal model asked about a picture it was only told about has nothing to look at. `read_image_file` closes that gap: it returns the bytes of the image itself as an MCP image content block, and the Host stores them as an asset exactly as it does for an uploaded image, so the next request carries the real picture.

Input is a single absolute `path`. The format is decided by the bytes, not by the extension: PNG, JPEG, WebP and GIF are accepted, the same four the Host's asset store recognizes. The structured result carries `path`, `mediaType`, `bytes`, `width`, `height`, `attached` and `error`. Dimensions are read from the file header and are reported as `null` when it does not parse; a header that cannot be read never stops the picture itself from being returned.

A file that is not one of those formats, an empty file, a path outside every `read` grant and a file above 15 MB are all refused with an `error` naming `read_text_file` for text or `get_file_info` for metadata. The limit matches the Host's own asset limit: a larger image would be rejected by the store that has to keep it, after the whole call had been paid for. A refused call carries no image block at all.

A tool image becomes an asset only when the run has a project; when image input is disabled for the connection (`ImageInputMode.Disabled`), the Host drops the image from the request and the model sees the structured metadata alone.

## zip_list, zip_read, zip_extract, zip_create

Archive tools work only inside the granted directories and reuse `PathGuard`: reading an archive and reading an entry need the `read` capability, writing an archive or extracting needs `write`. There is no access outside the grant roots, and a path outside every grant is refused before the archive is even opened.

`zip_list` returns `entryCount` and `entries` with `path`, `kind` (`file`/`directory`), `size`, `compressedSize`, and `modifiedAt`; the optional `pattern` is a glob over entry names, and a pattern that matches nothing yields an empty list rather than an error. `EntryCount`, `totalBytes` and `compressedBytes` describe the whole archive even when a cap or a pattern left fewer rows in `entries`. `zip_read` returns the contents of a single entry with `size` and `truncated`; a missing entry is an error that names `zip_list` as the way to see what the archive holds, and an entry that looks binary is reported as such rather than returned as garbled text. `zip_extract` unpacks the selected entries into `destination`, returns the written `files`, refuses to overwrite an existing file unless `overwrite` is true, and fails the whole call on a Zip Slip entry: an entry name never decides where a file lands, so a name that is rooted or climbs out with `..` is an error and nothing is written at all. The whole extraction is planned before the first write, so a call over the caps or colliding with an existing file extracts nothing rather than part of the archive. `zip_create` packs files and directories into a new archive, a directory contributing its files recursively under its own name with forward-slash entry names, skipping default service directories unless `excludeDefaults` is false, and writing to a temporary sibling moved into place, so a failed call leaves no half-written or destroyed archive.

Limits: 5000 entries and 131072 characters per listing, 262144 characters per entry read, and 10000 entries, 1024 sources and 268435456 uncompressed bytes per extraction or pack. Extraction is limited further by what is already on disk and by `pattern`, which is the way through an archive over the cap; the pack result lists at most 2000 written files and sets `truncated` instead of dropping the rest silently.

Not implemented: archive formats other than zip, entry comments and extra fields, encrypted or password-protected archives, and `read_media_file`-style extraction of a single entry to disk.

## grep_files

Content search. `path` points to a file or to a directory walked recursively; file selection is governed by `filePattern` and `excludePatterns`; service directories are skipped by default, as in `search_files`.

`query` is treated as a literal substring by default and compared case-sensitively; `ignoreCase` relaxes the comparison, `isRegex` switches to a regular expression. The matching itself, the walk, the ignore files and the globs all come from the [search engine](40-search-engine.md) rather than from a second implementation inside the tool: `regex` tries `RegexOptions.NonBacktracking` first, whose runtime is linear in the length of the line, and falls back to the ordinary engine with a two-second timeout only for a pattern the linear one cannot run — a backreference or a lookaround.

At most one match per line. `contextLines` adds the adjacent lines before and after; at file boundaries the arrays are shorter than requested rather than padded with empty lines, and without `contextLines` they are left out. `maxMatchesPerFile` (default 5) caps the number of quoted lines, while `matchCount` stays as the full number of matched lines in the file — file coverage matters more than completeness of output for any single one. A global size budget sits on top; any hit sets `truncated: true`.

A file with a zero byte in its first 8192 bytes is treated as binary and skipped; the same goes for files larger than 16 MiB and unreadable files. Their count is returned in `filesSkipped`, the read ones in `filesScanned`. Contents are decoded as UTF-8 with BOM detection, so files in single-byte encodings are read with distortion. A line longer than 400 characters is returned as a window around the match with truncation markers, while `column` remains the position in the real line.

`contextLines` is the one thing the result adds on top of the engine's own answer: the engine reports a match with its line number, and the file is read once more to collect the lines around it. A search without context therefore pays for the engine's single pass only.

## fetch

Only the `http` and `https` schemes are allowed; credentials in the URL are rejected. Up to 5 redirects, 30-second timeout, no more than 5 MiB read. HTML and XML are converted to Markdown by extracting headings, links, lists, and text; `script`, `style`, `head`, and similar elements are dropped. This is a tag-level transformation, not a DOM one. `raw` returns the body without conversion; other types (JSON, plain text) are returned as is. On truncation, a repeat call with `startIndex` equal to the received `nextIndex` continues reading.

`robots.txt` is not requested, so the tool is not intended for site crawling. Private and loopback addresses are not blocked: `process_run` under the same account already provides full network access, so a separate SSRF guard here would not create a new boundary.

## Access and lifecycle

The process runs under the Host account's permissions. `process_run_sandboxed` and `cs_run` always run in the [sandbox](38-process-sandbox.md) and reach only the session's grants, the chat's temporary directory and the read-only system locations. For `process_run`, working directory and directory grants are not a boundary: permission to run it can grant the program access to the files and network of that account.

The Host and the server pass only the selected system environment variables required to launch programs. Arbitrary Host variables and saved API credentials are not passed automatically. This does not stop the program itself from reading the credential files available to it.

On cancel or timeout, the process tree is terminated. On Windows the Job Object that carries the resource limits (see "Resource limits") also has `KILL_ON_JOB_CLOSE`: child processes that joined the job are terminated when the server closes. This is lifetime and resource management, not a security boundary. Background sessions and PTY are not implemented.

Each assistant tool call is recorded before execution, and the tool result before the next model request. History nodes preserve the provider call ID. When recovering or forking inside an unfinished pair, a message about the unknown result is added to the context. The previous call is not automatically re-executed. Network errors after a possible side effect stop the run.

## CLI

`session send` returns `status: awaiting_approval` and an `approval` object if a decision is required. The run keeps waiting on the Host; confirmation can be given in the Web or through a separate command:

```powershell
dotnet run --project src/AI.Cli -- session approve --session <id> --approval <approval-id> --allow true
```

To refuse, pass `--allow false`. The command returns the accepted decision; history can be read through `session show`. `GET /api/runs` contains the current state and new confirmation requests.

## Implementation and first-version boundaries

- `ModelContextProtocol.Core` 2.2.0 — client and server, initialization, stdio, discovery, and invocation.
- `JsonSchema.Net` 9.4.0 — input schema and structured result validation. The first version receives schemas only from the bundled server.
- `ProcessRunner` — standard Process API and process tree management on Windows.
- `ChatAgent` — sequential agent loop in the Application layer; `ChatRunDispatcher` retains control over queues, cancellation, revisions, and SSE snapshots.
- `DefaultToolSessionFactory` — one built-in server session per agent loop; the connection is recreated for each new run. Passes the project's directory grants to the server and canonicalizes path arguments before confirmation.
- `PathGuard` — directory grant check on the server side: absolute path, `..` removal, reparse-point resolution along the entire chain, containment, and capability.
- `HtmlText` — HTML to Markdown conversion using regular expressions, without a DOM and without external dependencies.

Pure.DI is retained. Microsoft.Extensions.AI and an agent framework are not introduced in the Application layer: the current integration uses the existing streaming Chat Completions adapter. Migrating adapters to ready AI abstractions remains a separate decision; a live prototype against an external paid endpoint was not performed.

Third-party stdio/HTTP server execution, OAuth, dynamic `list_changed`, the Responses API, History tools, and background processes remain next stages. Their existing settings do not mean execution is already wired.

## Verification

The standard command is `dotnet run --project build -- verify`.

Tests cover the real stdio MCP with `dotnet --info`, the 21-tool composition, fragmented model calls, schema validation, confirm/refuse/policy withdrawal, history recovery, both output streams, non-zero exit code, timeout, cancellation, environment, and child termination.

For FileSystem tools and `fetch` additional checks cover: refusal when grants are missing, capability and containment (including non-recursive grant, `..`, and relative path), parsing and filtering of `AI_CLIENT_DIRECTORY_GRANTS`, Markdown extraction from HTML, and an end-to-end scenario through a real stdio — `create_directory`, `write_file`, `read_text_file` with `tail`, `edit_file` with `dryRun` and a repeat failed replacement, `read_multiple_files`, `search_files`, `list_directory`, `directory_tree`, `get_file_info`, `move_file`, `delete_file`, and `delete_directory` along with a denial of deletion under a grant without the `delete` capability, refusal of a path outside the grant, and rejection of a relative path before confirmation.

For the archive tools an end-to-end scenario through the real stdio packs a directory, lists the archive with and without a glob, reads one entry and a missing one, unpacks it, refuses a repeat extraction without `overwrite`, refuses a Zip Slip entry contained in a hostile archive, refuses a path outside the grant for both listing and creating, and reports a plain file as not a valid zip archive.

For `read_image_file` an end-to-end scenario through the real stdio reads a PNG and a JPEG, checks that the media type and the header dimensions are reported for each, and asserts that the image block carries the file's own bytes; it also checks that a text file is refused with a pointer to `read_text_file` and that a path outside the grant is refused without any image block.

The publish build includes the server under `mcp`.

## AI.Assist for C# projects

Desktop and Host offer AI.Assist as an optional component selected in the full Windows installation.
Choose Custom to clear it. Rerun setup to add or remove it. The Host launches the packaged CLI
over stdio under its own stable server ID. Its 29 tools appear in a flat list. The core server
keeps cs_run. Historical AI.Assist wire names still work. Existing global, project, chat and branch
tool rules move to the new server. A disabled Default tools server starts the migration disabled.
Without the component, the server and its four dedicated skills are absent from the active catalog.
Saving settings preserves the inactive component's decisions for a later installation.
Search for AI.Assist or C# in Settings > Tools. Discover preserves matching saved policies.
Use defaults applies to every visible row. Filter the list first to keep unrelated overrides.
The permissions drawer shows which scope supplied the effective decision.

Discovery reads descriptors against an empty temporary directory. In a chat only readable
recursive roots are offered. A writable session requires recursive read and edit grants on
the same root. Before forwarding apply_change the Host checks every path in its recorded
preview again and rejects links. The CLI can resolve a nested directory up to the surrounding
repository, so grant the intended repository root. Discovery, subtasks and runs without a
chat do not reuse the idle workspace pool.

An idle workspace stays available for up to 15 minutes under the same user, project, chat,
branch and grants. At most four idle processes and eight active leases are retained.
A new process loses its compilation and plans. Start with sessions_list and session_status.
Use session_load for trusted projects only. MSBuild can execute project code. Both session_load
and apply_change default to Ask. All known AI.Assist queries and previews default to Allow.

### Component playbooks

The AI.Assist.Cli package supplies component.json beside its executable and
skills/<id>/SKILL.md. Each playbook includes SVG path data on the same 24 by 24 grid as the
client's icons. The Server tab displays the component icon and version from the manifest.
The host loads these playbooks at startup and filters the active catalog by global and project
server availability. The seven general C# workflows remain in the client. Restart after replacing
the package. A missing or incompatible manifest leaves the component playbooks unavailable.

For another packaged server, supply component.json alongside the registered executable. The schemaVersion 1
manifest contains id, name, version, icon, server (transport, entryPoint and arguments), and a skills
array of lowercase IDs. Match the registered identity and startup parameters exactly. For a DLL,
match the version in its deps.json. The host selects the executable. AI.Assist has a dedicated adapter for directory grants.
An invalid playbook cannot override a core skill.

### AI.Assist results

AI.Assist supplies the same JSON object to the model, history and structured result.
The common keys are `status`, `code`, `reason`, `nextAction`, `tier`, `generation` and `stale`.
Read the domain fields as well. In particular, `partial` can accompany `applied: true`.
Do not retry a write on that basis. Client-side plan and permission refusals preserve the
local failure flag and report `status: refused`. Older CLI versions receive a best-effort
projection when a field is missing. Other MCP servers keep their own response conventions.

### Testing a local CLI package

The client requests AI.Assist.Cli 1.0.0-beta06. Until the package is published, supply its directory with -p:AssistCliFeed=<absolute-directory>. To exercise an unpublished build use a unique
pre-release version every time because NuGet caches immutable package versions. From the
AI.Assist repository run the first command, then build from the AI.Client repository with
the absolute package directory as AssistCliFeed.

```powershell
dotnet pack src/AI.Assist.Cli -c Release -p:Version=1.0.0-beta06.local.1 -o .packages
dotnet build src/AI.Desktop -p:AssistCliVersion=1.0.0-beta06.local.1 -p:AssistCliFeed=D:/Projects/DevTeam/AI.Assist/.packages
```

The beta04 release includes find_unused_symbols, validate_change, extract_method_preview,
move_type_preview, change_signature_preview and organize_usings_preview. Check the discovered
schema before using forceReload or the direction parameter of call_graph. After switching
packages run Discover again. A changed schema can require a new policy decision.

## Adding a packaged MCP server

Use a stable GUID and a unique lowercase folder. The host trusts compiled descriptors only.
For an ordinary stdio server, three declarations cover Desktop, Host, discovery, project settings
and installer selection. No new session factory or Razor changes are needed.

1. Create `build/McpComponents/Sample.props`. The build compiles these trusted declarations into the host registry.

   ```xml
   <Project>
     <ItemGroup>
       <McpRegistration Include="f3797922-c195-4665-a354-068b0c258094"
         DisplayName="Sample tools" Folder="sample" EntryPoint="Sample.dll" Arguments="serve" />
     </ItemGroup>
   </Project>
   ```

   Separate arguments with a vertical bar or omit Arguments for no arguments. Managed DLLs run through dotnet. Native executables
   launch directly. The working directory is the packaged server directory. Each session
   has its own connection. Unknown tools default to Ask.

2. Create `build/McpComponents/Sample.targets`. Include the server and its runtime files.
   The build imports these files automatically. For a NuGet tool see `Assist.targets`.

   ```xml
   <Project>
     <ItemGroup>
       <McpComponentFile Include="$(MSBuildThisFileDirectory)sample/**/*" Folder="sample" />
     </ItemGroup>
   </Project>
   ```

3. Append one line to `build/Packaging/windows/McpComponents.iss`.

   ```iss
   #expr McpPackage("sample", "Sample tools", "Sample.dll")
   ```

For a clean core-only publish use `-p:IncludeMcpComponents=false` with a fresh output directory.
On other platforms omit the corresponding `mcp/components/<folder>` directory to exclude a server.
Test discovery with the payload present and absent, then verify disabling the server prevents calls.

The standard connector supplies no project grants or sandbox. Only package trusted servers.
For tools requiring scoped access, omit StdioArguments and register an IMcpServerConnection
in AI.Server composition with the component ID. Enforce grants on every write as AI.Assist does.
A missing custom connection fails closed. Never use a user-supplied command for a packaged ID.


## User-installed MCP Bundles

In local Settings > MCP servers > MCP Bundles, review a .mcpb, compare the SHA-256 with a trusted source,
and confirm installation. This is an unsigned stdio subset of [MCPB](https://github.com/modelcontextprotocol/mcpb/blob/main/MANIFEST.md).
Supported manifests use 0.2 or 0.3, a packaged first argument starting with `${__dirname}/`, and a dotnet,
node or python launcher on PATH. Only the optional directory setting project_root is supported.
Limits are 24 MiB compressed, 160 MiB expanded, 512 KiB for manifest.json and 4096 entries. No dependency scripts run during import.
The built-in `mcp_bundle` supports these read-only operations.

- `search` accepts a public query for the MCP Registry with GitHub repository fallback. An owner/repo query lists .mcpb assets from the latest GitHub release.
- `inspect` accepts a local path under a read grant. This remains the default operation.
- `download` fetches a versioned HTTPS GitHub release asset into memory and returns a launch plan and SHA-256. No files are persisted.
- `verify` compares an archive at path or url against a supplied sha256. Obtain the expected digest independently.

The application tool `mcp_bundle_manage` lists receipts with `list`. Use `install` or `update` with the reviewed sha256 and optional url.
The user chooses a local file when url is absent. The host verifies the bytes again before prompting. Update and `uninstall`
require a receipt id. Every mutation requires explicit interactive confirmation. Subtasks cannot make changes.
Updates stage the archive separately, preserve the server id and roll back on settings conflicts. Verify retained permissions
before enabling a new version. The installer does not enforce version ordering or verify publisher identity.

Use `mcp-search` to compare distributions and `mcp-import` to choose a workflow. Bundle playbooks cover `mcpb-import`,
`mcpb-update`, `mcpb-remove`, `mcpb-create` and `mcpb-diagnose`. The settings playbooks also describe manual management.

The host stores each bundle below the current user's mcp-bundles directory and registers a disabled external
server with Ask policy. Discovery or enabling runs code as the host user. Project directory grants cannot
sandbox external programs. Bundled component.json, playbooks and icons never grant host privileges.
For AI.Assist with native project grants and built-in playbooks use the installer component.
Disable a user server and stop sessions before confirming Uninstall. Removing a server from the ordinary
editor leaves the bundle on disk until Uninstall. The original archive and project files are retained.
