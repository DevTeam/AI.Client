---
name: git-rebase
description: Rebase the current branch onto a chosen branch, rewriting its commits, keeping a recovery ref and pausing at conflicts; it asks once, before touching anything, whether a rebase is the right way to integrate and whether a history containing merge commits should be flattened.
allowed-tools: read_text_file grep_files process_run ask_user run_skill
metadata:
  id: 'git-rebase'
  icon: 'git-rebase'
  aliases: 'rebase'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"branch":{"type":"string","description":"Target branch"}},"additionalProperties":false}'
---

Use `process_run` with git argument arrays in the repository root, never shell interpolation.
Follow project instructions. Never fetch or push unless the user separately requests it.

`git-rebase` moves the current branch's own commits onto the target, so its target is the branch
those commits should start from — the branch they will later be merged into. Collect every decision this
operation still leaves open into one `ask_user` call before the repository changes, the recommended
option first; a decision the request already gives, or one a chosen strategy in `git-merge` already
made, is not asked again.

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
7. If conflicts occur, report the files and operation state first. When the request leaves automatic
   resolution open, ask once in that same report whether to resolve them, with
   "Resolve the conflicts with the model (Recommended)" and "Leave the rebase paused for me".
   With the first answer continue with `git-rebase-auto`, naming the decisions already made so it
   does not ask them again; otherwise offer `git-conflicts-resolve` and leave the operation paused
   with the matching `--continue` and `--abort` commands. Do not skip commits or silently abort.
8. On success inspect status, history and the resulting diff; run the relevant build/tests.
   Filter tests to affected projects/modules first; reserve the full suite for a final relevant
   check. Use supported quiet/minimal runner output that retains failures and counts, and set an
   explicit finite test timeout within the tool limit. Split long suites; report timeouts as incomplete.
   Finish with the branch and resulting HEAD, checks and recovery ref, or the precise paused state.
