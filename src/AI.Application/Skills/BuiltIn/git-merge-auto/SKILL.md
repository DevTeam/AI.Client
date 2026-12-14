---
name: git-merge-auto
description: Merge a chosen branch into the current branch and resolve compatible conflicts automatically, asking once how to integrate when the target moved ahead — rebase first, a merge commit or a flat result — and keeping a recovery ref; never pushes.
allowed-tools: read_text_file grep_files process_run process_wait process_stop ask_user run_skill read_multiple_files edit_file write_file
metadata:
  id: 'git-merge-auto'
  icon: 'git-merge-auto'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"branch":{"type":"string","description":"Source branch"}},"additionalProperties":false}'
---

Use `process_run` with git argument arrays in the repository root, never shell interpolation.
Follow project instructions. Never fetch or push unless the user separately requests it.

Collect every decision this operation still leaves open into one `ask_user` call before the
repository changes, the recommended option first. A decision the request already gives — the
branch, the strategy, automatic conflict resolution, a flat result — is not asked again, and facts
the repository shows are reported instead of asked. Resolving conflicts automatically is what
choosing this skill asks for, so it is not questioned again.

1. Inspect `git status --porcelain=v1 -uall`, the current branch and HEAD, and any operation
   already in progress. Preserve all existing changes, including staged and untracked files.
   Do not start a new operation during a merge, rebase, cherry-pick or revert. Before history
   changes require a clean working tree and index; offer `git-stash` for local work instead of
   silently stashing, resetting, cleaning or discarding it.
2. Take the source/target branch from the user's exact request when provided. Otherwise call
   `ask_user` with `pickerKind: "branch"`, `repositoryPath` set to the absolute repository root,
   `options: []`, `allowOther: false`, and `multiSelect: false`. Read the full ref from
   `answers[].values`. This chooses the branch to integrate into the CURRENT branch, not a
   checkout. Resolve the chosen ref to its commit hash immediately before use and inspect the
   commits and diff involved.
3. Work out the shape of the integration and report it in one short paragraph: whether the source
   is already contained (`git merge-base --is-ancestor`), whether a fast-forward is possible and
   whether the target has commits the current branch lacks, whether the branch's own commits
   already contain merges (`git rev-list --merges <target>..HEAD`), and whether a trial merge
   would conflict (with `git merge-tree --write-tree HEAD <target>` or by comparing the paths both
   sides changed).
4. Ask once, in one `ask_user` call, only what those facts leave open:
   - "Integration", when a fast-forward is impossible and the request named no strategy:
     "Rebase onto <target> first, then merge (Recommended)", "Merge with a merge commit",
     "Leave both branches as they are".
   - "History", when the branch would end up with merge commits of its own and the integration
     answer did not decide the shape: "Rewrite my commits onto the target so the history stays
     flat (Recommended)" and "Keep the merge commits".
   A dismissed, declined, expired or interrupted answer changes nothing: stop and report the facts.
   With a rebase-first answer run `git-rebase` for the target first, then continue here with the
   merge as a fast-forward.
5. Record the original HEAD and create a unique backup ref under `refs/backup/ai-client/`
   with `git update-ref` and an expected absent old value; verify it points to the original HEAD.
   Keep this ref for recovery. Never overwrite an existing backup.
6. Run `git merge --no-edit <resolved-source-hash>` using the repository's normal
   fast-forward policy, adding `--ff-only` when the person chose a flat result. Do not force a
   squash, unrelated histories or a strategy the user did not request. Respect hooks and
   repository message conventions.
7. If conflicts occur, inspect `git status`, unmerged index entries and each file's base,
   ours and theirs, as well as the surrounding code and the affected commit. During rebase
   "ours" is the rebased target and "theirs" is the commit being replayed. Preserve both intents
   when they are compatible. Never use a blanket `-X ours`, `-X theirs`, whole-tree checkout,
   `reset --hard`, or `--skip` to make conflicts disappear. Handle deletes, renames and binary
   files explicitly. Use file editing tools for a reasoned resolution; stage only resolved paths.
   Ask the user when intent is ambiguous, showing the alternatives and recommended resolution.
   If declined, expired, interrupted or still unresolved, leave the operation paused and report
   exact conflicts and the matching `--continue` / `--abort` commands.
8. When the branch left with merge commits in its own commits and the person did not choose that
   shape, ask once whether to flatten it: "Rewrite the branch into a flat history (Recommended)"
   and "Keep the merge commits". Flatten by replaying the branch's own commits onto the target as
   `git-rebase` does, keeping the recovery ref.
9. Verify no unmerged entries or introduced conflict markers remain; run the relevant build/tests
   before continuing, and again after completion. Filter tests to affected projects/modules first;
   reserve the full suite for a final relevant check. Use supported quiet/minimal runner output
   that retains failures and counts. Set an explicit finite test timeout within the tool limit;
   continue a running process with `process_wait` and report a hard timeout as incomplete. Use a noninteractive Git editor only to accept
   the existing message when continuing. Repeat for each conflicted commit. Never bypass hooks
   or report success after a failed command. Finish with the resulting branch and HEAD, checks,
   resolutions made and the recovery ref, or the precise paused state.
