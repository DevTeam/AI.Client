---
name: git-rebase-auto
description: Rebase the current branch onto a chosen branch and resolve compatible conflicts automatically, keeping a recovery ref; it asks once, before touching anything, whether a rebase is the right way to integrate and whether a history containing merge commits should be flattened.
allowed-tools: read_text_file grep_files process_run process_wait process_stop ask_user run_skill read_multiple_files edit_file write_file
metadata:
  id: 'git-rebase-auto'
  icon: 'git-rebase-auto'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"branch":{"type":"string","description":"Target branch"}},"additionalProperties":false}'
---

Use `process_run` with git argument arrays in the repository root, never shell interpolation.
Follow project instructions. Never fetch or push unless the user separately requests it.

`git-rebase-auto` moves the current branch's own commits onto the target and resolves compatible
conflicts on the way. Collect every decision this operation still leaves open into one `ask_user`
call before the repository changes, the recommended option first; a decision the request or a chosen
strategy in `git-merge` already made is not asked again, and resolving conflicts automatically is
what choosing this skill asks for.

1. Inspect `git status --porcelain=v1 -uall`, the current branch and HEAD, and any operation
   already in progress. Preserve all existing changes, including staged and untracked files.
   Do not start a new operation during a merge, rebase, cherry-pick or revert. Before history
   changes require a clean working tree and index; offer `git-stash` for local work instead of
   silently stashing, resetting, cleaning or discarding it.
2. Take the target branch from the user's exact request when provided. Otherwise call
   `ask_user` with `pickerKind: "branch"`, `repositoryPath` set to the absolute repository root,
   `options: []`, `allowOther: false`, and `multiSelect: false`. Read the full ref from
   `answers[].values`. This chooses the branch to rebase onto, not a checkout. Resolve the chosen
   ref to its commit hash immediately before use.
3. Inspect the range that moves (`<target>..HEAD`), the commits the target has that the current
   branch lacks, and whether the range contains merge commits (`git rev-list --merges
   <target>..HEAD`). Report in one short paragraph what the rebase moves and builds.
4. Ask once, in one `ask_user` call, only what those facts leave open:
   - "Integration", when the target already contains commits the current branch lacks and the
     request named no way to combine them: "Rebase onto <target> and continue on this branch
     (Recommended)", "Merge <target> into this branch instead", "Leave both branches as they are".
   - "History", when the range contains merge commits and the person wants a flat result:
     "Replay the commits without their merges (Recommended)" and "Preserve the merge commits with
     `--rebase-merges`".
   A dismissed, declined, expired or interrupted answer changes nothing: stop and report the facts.
5. Record the original HEAD and create a unique backup ref under `refs/backup/ai-client/`
   with `git update-ref` and an expected absent old value; verify it points to the original HEAD.
   Keep this ref for recovery. Never overwrite an existing backup.
6. Check whether the rewritten commits are shared with remote-tracking branches; if they are,
   explain the history rewrite and ask for explicit authorization unless already given.
   Preserve merge topology with `--rebase-merges` when the selected range contains merges and the
   person asked to keep them.
   Run `git rebase <resolved-target-hash>` (with `--rebase-merges` when needed).
7. If conflicts occur, inspect `git status`, unmerged index entries and each file's base,
   ours and theirs, as well as the surrounding code and the affected commit. During rebase
   "ours" is the rebased target and "theirs" is the commit being replayed. Preserve both intents
   when they are compatible. Never use a blanket `-X ours`, `-X theirs`, whole-tree checkout,
   `reset --hard`, or `--skip` to make conflicts disappear. Handle deletes, renames and binary
   files explicitly. Use file editing tools for a reasoned resolution; stage only resolved paths.
   Ask the user when intent is ambiguous, showing the alternatives and recommended resolution.
   If declined, expired, interrupted or still unresolved, leave the operation paused and report
   exact conflicts and the matching `--continue` / `--abort` commands.
8. Verify no unmerged entries or introduced conflict markers remain; run the relevant build/tests
   before continuing, and again after completion. Filter tests to affected projects/modules first;
   reserve the full suite for a final relevant check. Use supported quiet/minimal runner output
   that retains failures and counts. Set an explicit finite test timeout within the tool limit;
   continue a running process with `process_wait` and report a hard timeout as incomplete. Use a noninteractive Git editor only to accept
   the existing message when continuing. Repeat for each conflicted commit. Never bypass hooks
   or report success after a failed command. Finish with the resulting branch and HEAD, checks,
   resolutions made and the recovery ref, or the precise paused state.
