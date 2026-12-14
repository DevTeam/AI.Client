---
name: git-cherry-pick
description: Apply one or several selected commits to the current branch in the chosen order, keeping a recovery ref and pausing at conflicts; it asks once, before applying anything, whether conflicts may be resolved automatically, never rewriting history or pushing.
allowed-tools: read_text_file grep_files process_run ask_user run_skill
metadata:
  id: 'git-cherry-pick'
  icon: 'git-commit'
  aliases: 'cherry'
  kind: 'playbook'
  parameters: "{\"type\":\"object\",\"properties\":{\"commits\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"repositoryPath\":{\"type\":\"string\",\"description\":\"Absolute checkout to integrate into; required when the target is a teammate\\u0027s worktree\"}},\"additionalProperties\":false}"
---

Use `process_run` with git argument arrays in the selected checkout, never shell interpolation.
Follow project instructions. Never fetch or push unless the user separately requests it.

1. If `repositoryPath` is supplied, verify it is an absolute, granted, registered worktree path
   and resolve it with `git rev-parse --show-toplevel`; every Git command and check in this skill
   uses that exact checkout. Otherwise use the project's checkout. Inspect
   `git status --porcelain=v1 -uall`, the current branch and HEAD, and any operation
   already in progress. Preserve all existing changes, including staged and untracked files.
   Do not start a new operation during a merge, rebase, cherry-pick or revert. Before history
   changes require a clean working tree and index; offer `git-stash` for local work instead of
   silently stashing, resetting, cleaning or discarding it.
2. Use the exact commits supplied by the user or, for an approved team's integration, the commits
   verified from its teammate reports and charter. Otherwise call `ask_user` with `pickerKind: "commit"`,
   the absolute `repositoryPath`, `options: []`, `allowOther: false`, `multiSelect: true`.
   Read hashes from `answers[].values` in selection order. Inspect each diff and parents,
   validate each revision as a commit with `rev-parse --verify --end-of-options` and show the
   proposed application order. Explain dependencies if the chosen order is not suitable;
   do not silently reorder. Merge commits need an explicitly chosen mainline parent.
   Ask only for a missing decision or an operation the user has not authorized; use
   "Proceed (Recommended)" first. A declined, expired or interrupted question changes nothing.
   If a required branch or commit is still missing after dismissal or a partial answer, stop
   and report it; never choose an arbitrary target. An explicitly authorized exact operation
   needs no second confirmation. Combine these questions and the ones below into one `ask_user`
   call when they are still open at the same point.
3. Ask once, in that same call, whether conflicts may be resolved automatically when the commits
   touch paths this branch also changed: "Resolve the conflicts with the model (Recommended)" and
   "Pause at the conflicts for me". Choosing the first answer authorizes `git-conflicts-resolve`
   later, so a conflict does not need a second question.
4. Record the original HEAD and create a unique backup ref under `refs/backup/ai-client/`
   with `git update-ref` and an expected absent old value; verify it points to the original HEAD.
   Keep this ref for recovery. Never overwrite an existing backup.
5. Run `git cherry-pick <hash>...` in the agreed order. Apply merge commits separately with
   the agreed `-m` parent. If a commit becomes empty, explain why and ask before skipping it.
6. If conflicts occur, resolve them with `git-conflicts-resolve` when step 3 chose that, and
   otherwise do not invent a resolution: report the files and operation state and leave the
   operation paused with the matching `--continue` and `--abort` commands. Do not skip commits or
   silently abort.
7. On success inspect status, history and the resulting diff; run the relevant build/tests.
   Filter tests to affected projects/modules first; reserve the full suite for a final relevant
   check. Use supported quiet/minimal runner output that retains failures and counts, and set an
   explicit finite test timeout within the tool limit. Split long suites; report timeouts as incomplete.
   Finish with the branch and resulting HEAD, checks and recovery ref, or the precise paused state.
