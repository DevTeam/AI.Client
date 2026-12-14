---
name: git-merge
description: Merge a chosen branch into the current branch, asking once how to integrate when the target moved ahead — rebase first, a merge commit or a flat result — and offering automatic conflict resolution, keeping a recovery ref; never pushes.
allowed-tools: read_text_file grep_files process_run ask_user run_skill
metadata:
  id: 'git-merge'
  icon: 'git-merge'
  aliases: 'merge'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"branch":{"type":"string","description":"Source branch"}},"additionalProperties":false}'
---

Use `process_run` with git argument arrays in the repository root, never shell interpolation.
Follow project instructions. Never fetch or push unless the user separately requests it.

Collect every decision this operation still leaves open into one `ask_user` call before the
repository changes, the recommended option first. A decision the request already gives — the
branch, the strategy, automatic conflict resolution, a flat result — is not asked again, and facts
the repository shows are reported instead of asked.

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
3. Work out the shape of the integration before asking anything, and report it in one short
   paragraph:
   - whether the source is already contained in the current branch (`git merge-base
     --is-ancestor`), so nothing has to happen;
   - whether a fast-forward is possible, and whether the target already contains commits the
     current branch lacks, which is when the integration has to rebase first or create a merge
     commit;
   - whether the branch's own commits already contain merge commits (`git rev-list --merges
     <target>..HEAD`), because another merge commit keeps a history that is not flat;
   - whether a trial merge would conflict, with `git merge-tree --write-tree HEAD <target>` where
     the installed Git supports it, or else by comparing the paths both sides changed.
4. Ask once, in one `ask_user` call, only the questions those facts leave open:
   - "Integration", when a fast-forward is impossible and the request named no strategy:
     "Rebase onto <target> first, then merge (Recommended)" because it keeps the branch history
     flat, then "Merge with a merge commit", then "Leave both branches as they are".
   - "Conflicts", only when the trial merge reports conflicts or both sides changed the same
     paths: "Resolve the conflicts with the model (Recommended)" and "Pause at the conflicts for
     me".
   - "History", only when the branch would end up with merge commits in its own commits and the
     integration answer did not already decide the shape: "Rewrite my commits onto the target so
     the history stays flat (Recommended)" and "Keep the merge commits".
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
7. If conflicts occur, continue with `git-merge-auto` when automatic resolution was chosen,
   naming the decisions already made so it does not ask them again. Otherwise do not invent a
   resolution: report the files and operation state and offer `git-conflicts-resolve`; leave the
   operation paused with the matching `--continue` and `--abort` commands. Do not skip commits or
   silently abort.
8. When the merge left the branch with merge commits in its own commits and the person did not
   choose that shape, ask once whether to flatten it: "Rewrite the branch into a flat history
   (Recommended)" and "Keep the merge commits". Flatten by replaying the branch's own commits onto
   the target as `git-rebase` does, keeping the recovery ref.
9. On success inspect status, history and the resulting diff; run the relevant build/tests.
   Filter tests to affected projects/modules first; reserve the full suite for a final relevant
   check. Use supported quiet/minimal runner output that retains failures and counts, and set an
   explicit finite test timeout within the tool limit. Split long suites; report timeouts as incomplete.
   Finish with the branch and resulting HEAD, checks and recovery ref, or the precise paused state.