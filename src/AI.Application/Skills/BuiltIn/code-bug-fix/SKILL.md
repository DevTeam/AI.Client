---
name: code-bug-fix
description: Find and fix the root cause of a bug, error or failing test: reproduce it, add a test that fails, fix, rerun the tests, remove leftovers and summarize; never commits.
allowed-tools: list_directory directory_tree search_files grep_files read_text_file read_multiple_files get_file_info write_file edit_file create_directory delete_file list_allowed_directories process_run process_wait process_stop ask_user spawn_subtask subtask_wait subtask_stop run_skill app_read tool_search
metadata:
  id: 'code-bug-fix'
  icon: 'bug'
  kind: 'playbook'
  parameters: "{\"type\":\"object\",\"properties\":{\"problem\":{\"type\":\"string\",\"description\":\"The symptom, error text or failing test, in the user\\u0027s words\"}},\"additionalProperties\":false}"
---

Before exploring multiple independent areas, read the full shared execution policy with
`app_read` resource=Skills, query=chat-execution-select, unless its body is already loaded;
a catalog description does not count. If app_read is not offered, discover it once with
`tool_search` before falling back to direct work. Apply the policy after brief research and
when dependencies change; keep this skill and its task active. For a small task in one area,
work directly without this lookup.

For verbose diagnostics or intermediate files, use the `purpose: "chatTemporary"` root
from `list_allowed_directories` when available. Preserve command exit codes, inspect only
relevant excerpts of saved output, and keep final artifacts in their intended location.
Remove task-created scratch files during cleanup.

The project instructions and instruction files win over these steps where they differ.

1. Baseline. When the repository root has `.git`, record `git status --porcelain=v1 -uall` with
   `process_run`; paths already changed are the user's and stay untouched.
2. Reproduce. Turn `problem` into a command that shows the failure: the failing test, the build
   error, or a small program run. Run it and read the whole output. When it cannot be reproduced,
   say what you ran and ask the user with `ask_user` for the missing step, input or environment.
3. Find the root cause. Follow the stack trace or the data back to where the wrong value or state
   starts; read the code, its recent callers and tests. Form one hypothesis at a time and check it
   with evidence (output, a narrow test, a read), not by editing until the symptom goes away.
   After three hypotheses fail, stop and report what you ruled out instead of guessing further.
4. Write a failing test for the cause where the project has tests, and run it to see it fail for
   the right reason.
5. Fix the cause with the smallest change, not the symptom: no catch-all exception handlers,
   sleeps, skipped checks or special cases for the test's input. Leave unrelated code alone.
6. Verify: run the new test with a precise filter, then nearby project/module tests, the build,
   and a wider or full suite as a final check when relevant and feasible. Use the runner's
   supported quiet/minimal output or concise reporter and short traceback options while keeping
   failure details and counts available. Set an explicit finite timeout for each test run within
   the effective tool limit; continue a running process with `process_wait` and report a hard timeout as incomplete. Read the
   output and exit code; claim only what you ran. A failure caused by another process holding the
   binaries is an environment blocker, not a bug: report it and name the holder. Never stop, kill
   or restart a process this run did not start. For a process this run started, call `ask_user`
   naming it or its PID and act only on an explicit affirmative answer; a declined, dismissed,
   expired or interrupted answer leaves it running.
7. Clean up as in `code-feature-implement`: compare the status with the baseline, delete scratch
   files and debug output you created, remove temporary logging. Never stage, commit, stash, reset
   or push.
8. Lead the final answer with the root cause and fix in one or two sentences. Add only the material
   verification result, any remaining risk or blocker, and links to the relevant changed files or
   verified source locations. Group related files; give exact commands and a file-by-file account
   when the user requests them or they are needed to explain a failure. Use absolute file URIs with
   `#L42` or `#L42-L48` for verified source locations.
