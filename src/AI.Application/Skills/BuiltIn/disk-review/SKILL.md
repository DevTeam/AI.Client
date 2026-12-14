---
name: disk-review
description: Free space on a Windows drive — measure what fills it, separate safe deletions from moves onto another disk, and apply only the actions the user confirms one by one, reporting the freed space.
allowed-tools: app_read tool_search process_run trigger_wait ask_user
metadata:
  id: 'disk-review'
  icon: 'hard-drive'
  aliases: 'disk'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"drive":{"type":"string","description":"Drive letter to free, such as C:"},"targetDrive":{"type":"string","description":"Drive that may receive moved data or spill files, such as D:"},"mode":{"type":"string","enum":["analyze","cleanup"],"description":"analyze reports only; cleanup applies the actions the user confirms"}},"additionalProperties":false}'
---

Before exploring multiple independent areas, read the full shared execution policy with
`app_read` resource=Skills, query=chat-execution-select, unless its body is already loaded;
a catalog description does not count. If `app_read` is not offered, discover it once with
`tool_search` before falling back to direct work.

Run PowerShell through `process_run` with `-NoProfile -ExecutionPolicy Bypass -Command` and
`$ErrorActionPreference='SilentlyContinue'`. Report sizes in GB and report in the user's language.

1. Work from `drive` and `mode`; ask in one `ask_user` call only for what is missing — the drive to
   free (`answerStyle='buttons'` with the detected fixed disks, the fullest first and recommended),
   the mode ("Analyze and clean up after confirmation (Recommended)" or "Analyze only"), and, when a
   move looks likely, the `targetDrive`. A dismissed answer means report only and change nothing; an
   expired or interrupted answer ends the run without changes. Skip the paths the user has forbidden
   and, by default, shared and other people's profile directories.
2. Measure the baseline before touching anything: free and total space per fixed disk, and which
   physical disk and media type (SSD or HDD) each letter lives on. `Get-CimInstance
   Win32_LogicalDisk -Filter "DriveType=3"` gives the sizes; `Get-Partition | Where-Object
   DriveLetter` joined with `Get-PhysicalDisk` gives the media. Keep that figure as the comparison
   for the report, and keep the media types: moving hot data from an SSD to an HDD costs speed and
   is a cost to state, not a win.
3. Size the top-level directories of `drive` in one pass (recurse with `-Force`, skip junctions and
   access-denied paths, sort descending, take the first 15). Such a scan can take minutes:
   `process_run` may answer `status: running`, which is not a failure. Wait with `trigger_wait` type
   `process_completed` and the returned `processSessionId` with a generous `timeoutMs`, and repeat
   the wait; never restart or split the scan because a wait expired.
4. Drill down only into the largest two or three results, and run the checks that actually find
   space on a developer machine, recording each finding in GB:
   - user profile: `AppData\Local` and `AppData\Roaming` second-level folders, and `Temp` split by
     entry with its last-write time so old and in-use items are distinguishable;
   - package caches: `.nuget`/`NUGET_PACKAGES`, `.m2`, `.cache`, `npm-cache`, `.gradle`, `pip`,
     `miniconda`;
   - agent and tool leftovers: session, log and transcript folders of AI clients and editors;
   - containers: `Docker\wsl\disk\*.vhdx`, the settings keys `CustomWslDistroDir`, `DataFolder` and
     `DiskSizeMiB`; `wsl -l -v` and every `ext4.vhdx` size;
   - IDEs: `AppData\Local\JetBrains` and `Roaming\JetBrains` per version, so versions older than
     the installed one are visible; 1C:EDT `installations` and `heap-dumps`;
   - runtimes: `dotnet --list-sdks`, `dotnet --list-runtimes`, and the `dotnet` payload folders
     under `Program Files` and `ProgramData` for duplicated SDK copies;
   - system files: `pagefile.sys` size together with total RAM, the hibernate flag from
     `HKLM\SYSTEM\CurrentControlSet\Control\Power`, `Windows\WinSxS`, `Windows\Installer`,
     `SoftwareDistribution\Download`, `$Recycle.Bin`, and `vssadmin list shadowstorage` (a
     permission error without elevation is expected: note it rather than retrying).
5. Sort the findings into three buckets, each with its measured size, how it is reclaimed, whether
   elevation is needed and what it costs in speed:
   - safe: temporary files older than a chosen age, stale tool versions a newer installed version
     replaces, agent logs, Windows component cleanup through
     `DISM /Online /Cleanup-Image /StartComponentCleanup`, the recycle bin;
   - moves and resizes: container images, WSL distributions, the pagefile, cold repositories and
     package caches — only onto `targetDrive`, and only after saying plainly that an HDD target
     slows restores and builds;
   - never: hot build caches and active repositories off an SSD, `WinSxS` or `Windows\Installer` by
     hand, and anything outside a cache, temp or tool-version root.
   Prefer shrinking the pagefile to a fixed size when RAM is large, and moving it only with the
   slowdown accepted; treat a drive under about 10% free as needing a lasting fix, not a clean-up.
6. Report the buckets, then — in `cleanup` mode — ask with `ask_user` `multiSelect` which actions to
   apply, safest and highest-yield first, and treat an empty answer as report only. In `analyze` mode
   stop here with the report.
7. Apply one action at a time. Show its exact paths with measured sizes, or the exact command for a
   resize or a move, and confirm it with `ask_user` `answerStyle='buttons'` ("Apply (Recommended)" /
   "Skip"); act only on the affirmative, and a dismissed, expired or interrupted answer skips that
   action and leaves it in the report. Delete only inside the roots named in the confirmation, only
   files older than the age filter, with each resolved path checked against its expected root; never
   a document folder and never a path outside the confirmed list. A locked file is not permission:
   report which process holds it and let the user decide. This playbook never stops, kills or
   restarts a process it did not start — Docker, WSL, an IDE or any service is stopped by the user or
   after an `ask_user` that names that exact process. Steps needing elevation (`DISM` cleanup,
   pagefile, shadow storage, `Windows\Installer`) are printed as commands for the user to run in an
   elevated window and are never reported as done.
8. Verify by re-measuring free space on `drive` and comparing it with step 2. The final answer
   contains the whole report: the baseline, the findings table with sizes and costs, each action
   applied with the freed space, what was skipped, the commands left to the user, and the one lasting
   change that would stop the drive filling again.
