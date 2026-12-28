---
name: code-review
description: Review selected code, working-tree changes, branches or commits for correctness, compatibility and concurrency with actionable source evidence; changes nothing.
allowed-tools: list_directory directory_tree search_files grep_files read_text_file read_multiple_files get_file_info list_allowed_directories process_run ask_user app_read spawn_subtask subtask_wait subtask_stop run_skill tool_search
metadata:
  icon: 'code-review'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"focus":{"type":"string","description":"The review focus or acceptance criteria"},"paths":{"type":"array","items":{"type":"string"},"maxItems":200,"description":"Files or directories to work on, only when provided or already selected"},"scope":{"type":"string","enum":["files","working-tree","branches","commits"]},"branches":{"type":"array","items":{"type":"string"},"maxItems":200},"commits":{"type":"array","items":{"type":"string"},"maxItems":200},"base":{"type":"string","description":"The comparison base branch or commit, if specified"}},"additionalProperties":false}'
---

Before exploring multiple independent areas, read the full shared execution policy with
`app_read` resource=Skills, query=chat-execution-select, unless its body is already loaded;
a catalog description does not count. If app_read is not offered, discover it once with
`tool_search` before falling back to direct work. Apply the policy after brief research and
when dependencies change; keep this skill and its task active. For a small task in one area,
work directly without this lookup.

The user's instructions take precedence over this playbook. Follow AGENTS.md, CLAUDE.md,
CONTRIBUTING and the repository's build, test and style conventions. Ask questions and report
results in the user's language. Use `process_run` with an executable and argument arrays, not
interpolated shell commands. Directory grants and ordinary tool approvals still apply.

1. Establish the scope from the user's request and `paths`, or infer it from named symbols,
   diagnostics and project structure. For a Git review, defer branch/commit selection to step 3;
   do not open a path picker merely because a Git reference is missing. Search before reading.
   For file/module reviews ask only when the scope is genuinely
   ambiguous: use `ask_user` with `pathKind: "file"` for one file or `pathKind: "directories"`
   for modules/directories, `options: []` and `allowOther: false`. Read a file from
   `answers[].other` and directories from `answers[].paths`. Verify selected paths are inside
   granted directories; a picker does not grant access. Do not ask again for values already given.
   For choices with options put the recommendation first with " (Recommended)". Declined stops
   the work concerned; expired or interrupted leaves that decision unresolved. Dismissed permits
   a justified conventional choice, which must be stated; never invent a missing target.
2. Read relevant project instructions; source, callers and tests must match the review input.
   For historical reviews read them from the resolved commits in step 4 rather than assuming the
   local checkout represents those revisions. If there is Git, record
   `git status --porcelain=v1 -uall` in the repository root. Existing modifications are the
   user's work: preserve them, and edit such files only as needed for this authorized task.
   Never discard or overwrite unrelated changes.
Keep this skill read-only: do not edit source, install dependencies, run migrations, stage,
commit, checkout, stash, reset or push. Use investigation commands that do not mutate application
data or repository files. Report any unavailable evidence instead of treating it as verified.

When a diff is too large for the tool response, use the `purpose: "chatTemporary"` root from
`list_allowed_directories` for a task-only copy if available. Inspect relevant hunks, keep source
unchanged, and remove the scratch copy after review.

For a bounded set of independent correctness questions, assign one reviewer per question.
When delegation is available and allowed, keep one substantial question yourself and launch
the other independent investigations before reading their files. Include the user's scope and
limits in each brief. Ask for one verdict, the decisive evidence with file and line references,
and any material uncertainty. Avoid speculative edge cases outside the question.

Apply steps 3–5 once per question, by its assigned reviewer. For narrow questions, inspect
only the code necessary to decide them. A supported answer ends that investigation.
A worker's verified citations and verdict satisfy the source inspection for its question.
After collection, go directly to steps 6–7. Only reopen a delegated area to resolve a specific
contradiction or missing evidence essential to the requested verdict. Keep any such check
within the original scope and file limit.

3. Determine the review source from `scope` and the request. For uncommitted changes inspect
   both staged and unstaged diffs plus relevant untracked source; keep existing changes visible
   as review input. For files/modules read the implementation and callers. For branches or
   commits use exact values already supplied, otherwise call `ask_user` with
   `pickerKind: "branch"` or `pickerKind: "commit"`, the absolute `repositoryPath`,
   `multiSelect: true`, `options: []` and `allowOther: false`. Read full values from
   `answers[].values`. Without a required selection, stop and report it, never guess targets.
4. Resolve Git revisions as commits with `git rev-parse --verify --end-of-options` before
   constructing comparisons. For a branch use its merge base with the specified `base`, or
   the known target branch; clarify when the base is ambiguous. Review each selected branch
   separately unless the user asked for a comparison. For selected commits inspect their
   patches and surrounding committed code, including merge parents when relevant. Use
   `git show`/diff on resolved hashes; never checkout or mix local source into a historical
   review as though it were the reviewed revision.
5. Trace suspicious behavior through callers, contracts and tests. Focus on functional errors,
   boundary cases, compatibility, resource lifetime, error handling, authorization and races.
   Establish a concrete trigger and consequence for each finding; separate verified defects
   from questions needing evidence. Read-only inspection is the default; do not execute
   untrusted reviewed code or run a check that mutates application data.
6. Prioritize findings by impact. Give each actionable finding a verified file/line at the
   reviewed revision, the failing scenario, consequence and focused correction. Link verified
   source locations with absolute file URIs ending in `#L42` or `#L42-L48`. Omit cosmetic
   preferences unless the user requested style review. This is a correctness review;
   pre-commit housekeeping belongs to `code-changes-review`.
7. The final answer contains findings first, with severity and source references, followed by
   review scope and validation limits. When no supported findings exist, say so without
   claiming the code is defect-free. Do not apply fixes; a later request can authorize them.

## C# and .NET projects

When AI.Assist is available, use tool_search and run_skill with code-impact for the relevant C# analysis. Keep the original task scope and approval policy. Have the delegated skill check session_status after edits. Report coverage gaps for partial, stale or refused results. For not_found or error, verify the target and use available source evidence before drawing conclusions. Confirm behavior against source and the targeted build or tests.
