---
name: git-manage-worktree
description: Create an isolated Git worktree on a new local branch or finish with it — remove it together with its branch, keep its branch, or keep both — after asking once about the branch that already carries uncommitted changes; never loses work.
allowed-tools: list_allowed_directories process_run ask_user read_text_file get_file_info create_directory run_skill
metadata:
  id: 'git-manage-worktree'
  icon: 'git-branch'
  aliases: 'worktree'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"action":{"type":"string","enum":["create","remove"]},"repositoryPath":{"type":"string"},"worktreePath":{"type":"string"},"branchName":{"type":"string"},"baseCommit":{"type":"string"}},"additionalProperties":false}'
---

Use `process_run` with Git argument arrays, an absolute `workingDirectory`, and no shell
interpolation. A team may run this playbook after the user chose separate worktrees in
`team-assemble`; that choice authorizes the exact creation of those worktrees, and the final
decision about keeping or removing them is still the person's. Outside a team, collect every open
decision — action, repository, destination, branch, base, keeping or removing the worktree — into
one `ask_user` call, the recommended option first, and ask nothing the request already answers.

1. Verify Git is available. Resolve `repositoryPath` with `git rev-parse --show-toplevel`; use the
   returned absolute root, not an assumed current directory. Check `git worktree list --porcelain`,
   the repository status and the project directory grants with `list_allowed_directories`. A
   worktree path must be fully qualified, absent for creation or registered for removal, and
   covered by a persistent project recursive read/write grant, not a chat temporary directory.
   Never use a process to reach outside those grants.
   If the chosen path lacks access, ask the user to grant its existing parent through
   `project-directory-add` using `run_skill` or choose an accessible path; do not create it first.
2. For creation, resolve `baseCommit` (or an explicitly chosen ref) to a commit with
   `git rev-parse --verify --end-of-options <ref>^{commit}`, then verify the new branch name with
   `git check-ref-format --branch`
   and that `refs/heads/<branchName>` does not exist. Check the destination's resolved parent:
   it must not be `.git`, a symlink/junction leading elsewhere, an existing worktree, or an
   unrelated directory. If it is inside the repository, verify the destination is ignored by
   Git before creation; do not modify tracked `.gitignore` or local excludes on the user's behalf.
   Do not assume uncommitted files from the source checkout appear in the new worktree. If its
   parent does not exist, create only that verified parent within the granted directory.
3. When the current checkout has uncommitted or staged changes that this task did not create, ask
   once before creating anything, in the same call as the other open creation decisions:
   "Work in a separate worktree (Recommended)" and "Work in the current checkout". The first
   answer keeps the person's unfinished work untouched in the current checkout, which is what a
   worktree starts from; the second means the task works next to that work, without stashing,
   committing or discarding it. A dismissed, declined, expired or interrupted answer creates
   nothing.
4. When the exact create action is authorized, run `git worktree add -b <branchName>
   <worktreePath> <baseCommit>`. Inspect the result, `git worktree list --porcelain`, the new
   worktree's HEAD, branch and status. If Git fails after creating anything, leave it intact and
   report the actual path and branch for recovery; do not retry with `--force`. When Git fails
   because another process holds a lock — an IDE, another Git command, another chat's run —
   report the holding process and name it instead of freeing it. Never stop, kill or restart a
   process this run did not start; for a Git process this skill started, call `ask_user` naming it
   or its PID and act only on an explicit affirmative answer, while a declined, dismissed,
   expired or interrupted answer leaves it running.
5. When the worktree's work is finished and its changes are integrated, finish with it: resolve
   and verify the exact registered worktree path, its branch, HEAD, `git status --porcelain=v1
   -uall`, and whether its commits are contained in the branch they were integrated into. Never
   finish with a dirty worktree or the main checkout. Show the path, the retained commits and what
   deleting the branch would drop. Then ask once, in one `ask_user` call:
   - "Worktree": "Remove the worktree and delete its branch (Recommended)" when the commits are
     integrated and the worktree is clean, because the work is already in the target branch;
     "Remove the worktree, keep its branch for recovery"; "Keep the worktree".
   Dismissed, expired or interrupted keeps everything, and declined changes nothing.
   Remove with `git worktree remove <worktreePath>` without `--force`, verify the path is no longer
   registered, and delete the branch only when that answer asked for it, with `git branch -d` — the
   safe delete that refuses unmerged commits — and never `-D`. Never prune unrelated worktrees and
   never delete a branch whose commits are not integrated.
6. Report the created or removed path, branch, base or retained HEAD, whether the branch was kept,
   and any incomplete action.
