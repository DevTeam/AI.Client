---
name: debug-memory-analyze
description: Diagnose why a running .NET process holds or grows its memory — measure it over time, decide between a managed leak, cache growth, unmanaged memory and normal retention, then prove the growing types with a managed heap dump; changes nothing in the code and never restarts or stops the process.
allowed-tools: app_read tool_search list_allowed_directories process_run process_wait trigger_wait process_stop read_text_file grep_files search_files cs_run ask_user plan_update run_skill
metadata:
  id: 'debug-memory-analyze'
  icon: 'gauge'
  aliases: 'memory-leak memory-growth'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"process":{"type":"string","description":"Process id or process name the user named"},"symptom":{"type":"string","description":"What the user observed, such as growth, an out-of-memory failure or a hang"},"scenario":{"type":"string","description":"Workload that produces the growth, when known"},"window":{"type":"string","description":"Observation window the user allows, such as 5 minutes"}},"additionalProperties":false}'
---

Before exploring multiple independent areas, read the full shared execution policy with
`app_read` resource=Skills, query=chat-execution-select, unless its body is already loaded;
a catalog description does not count.

Keep scratch data — counters, dumps, scripts — in the `purpose: "chatTemporary"` root from
`list_allowed_directories`, and remove it when the work ends. A managed heap dump of a real service
contains user data: keep it in that root and delete it at the end unless the user asked to keep it.

This playbook observes a process that belongs to the user. It never stops, kills or restarts the
process it inspects, and never calls `process_stop` on it — not after a dump, not on a timeout, not
because a tool reports the process as unresponsive. A tool this playbook started for its own
attachment (`dotnet-counters`, `dotnet-dump`) is stopped only when the user confirms it via
`ask_user` naming it; a dismissed, expired or interrupted answer leaves it running. Restarting the
service is the user's decision and their step.

1. Resolve `process`, `symptom`, `scenario` and `window`; ask in one `ask_user` call only for what is
   missing — whether to inspect an existing process or start the app under observation
   (`answerStyle='buttons'`, the existing process first), the allowed windows for the counters
   (5 or 15 minutes), and whether a managed heap dump may be taken (an ephemeral pause of the process
   while it writes). A dismissed answer means counters only and no dump; an expired or interrupted
   answer ends the run without a dump.
2. Identify the target and the symptom in numbers: the pid, start time from the host clock
   (`[DateTimeOffset]::Now` when PowerShell runs the check), runtime version, whether it is a .NET
   process at all, the current working set, private bytes and GC total memory. On Windows
   use `Get-Process` and `Get-CimInstance Win32_PerfRawData_NETFramework_NETCLRMemory` or `Get-Counter`;
   a container or a remote host needs its own route and is reported as a limit of the run. Take the
   first sample as the baseline and note the machine's RAM to say how far it can grow.
3. Separate managed from unmanaged before attaching anything: if private bytes rise while the
   managed heap stays flat, look at native allocations (images, sockets, GPU, interop) and skip the
   heap dump. Check that the growth is real and not one of the ordinary explanations — a warm cache
   that settles at a ceiling, a working set that relocates into the pagefile, a large but stable
   startup allocation. The finding here is a shape over time, not a single number.
4. Measure with `dotnet-counters monitor --process-id <pid> --counters
   System.Runtime[gc-heap-size,gen-0-size,gen-1-size,gen-2-size,loh-size,poh-size,alloc-rate,gc-count]
   ` and a bounded duration when the tool is available. Capture the series to a file in the chat
   temporary directory instead of printing it, drive the `scenario` workload, and keep the same
   window after it stops so growth and retention are distinguishable. Read the used part of the
   series with one `cs_run` script and report the trend, not every sample. If a global tool is
   missing, ask before installing it into the user profile; without it, fall back to process
   counters and say that managed detail was not available.
5. Decide from the shape: gen2 and LOH growing and never collected points to a managed leak or an
   unbounded cache; gen0 and allocation rate high with a flat heap points to allocation pressure;
   managed heap flat with private bytes rising points to native memory; heap flat altogether points
   to normal retention and the right answer is that there is no leak — say so plainly and name what
   the numbers show.
6. Prove it on the heap with `dotnet-gcdump` or `dotnet-dump` when the user allowed it: for a dump
   path run `dotnet-dump analyze <file>` with `dumpheap -stat`, `dumpheap -stat -type <Type>` and
   `gcroot <address>`, and compare two dumps taken a window apart to rank types by growth rather
   than by size. With `dotnet-gcdump collect` read the top types and their retainers. Read the
   command output from the saved file and quote only the growing types with their counts and bytes.
7. Connect the evidence to the code: find the owners of the growing types in the sources with
   `grep_files` and `search_files` and point at the field, the cache, the event subscription or the
   static collection that holds them, with a file link. A framework or third-party type is not the
   end of the line: read its options class, because a static default reached through a shared
   options instance is exactly how a per-call construction is retained. Nothing here changes code.
8. Prove the cause with a reproduction, because a live count shows how much is retained and only a
   loop shows why it comes back. One `cs_run` script writes and runs a minimal standalone project
   in the chat temporary directory, reproducing the suspected call in a loop, measuring
   `GC.Collect`, `GC.WaitForPendingFinalizers`, `GC.Collect` and `GC.GetTotalMemory(true)` before
   and after, plus the size of the hidden collection when that is what grows. Run the same loop with
   the proposed fix and report both as kilobytes retained per iteration. A reproduction that does
   not show the growth is a finding too: say so, and demote the hypothesis instead of keeping it
   because it was plausible.
9. Check the runtime's own memory policy before blaming code: the garbage collection mode in the
   published `runtimeconfig.json` and the project properties that set it (server collection
   allocates a heap per logical processor and keeps released regions), the maximum heap size, and
   whether the application ever reaches a generation 2 collection while idle. This explains a
   committed size far above the live heap, and the fragmentation figure tells holes from objects.
10. The final answer contains: the symptom in measured numbers and the shape over time; the verdict
   with the evidence behind it and the alternative shape it is not; the growing types with counts,
   retained size and where in the code they are held; the one most likely root cause; what was
   measured, and what stayed unverified because a tool, a permission or a remote host was missing.
   Rank the fixes by measured effect, each with the file and line it would change, and say which
   ones the reproduction proved and which are inferred from the runtime policy.
   Close with the fix or the next measurement the evidence supports, and offer `code-bug-fix` or
   `code-performance-optimize` when the user wants the change made; this playbook only diagnoses.
   End by deleting the dumps, unless the user asked to keep them.
