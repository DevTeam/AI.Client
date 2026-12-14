---
name: git-commit
description: Commit the paths that belong to the task after the user asks to, leaving unrelated and stray paths untouched: a clear request is committed without a question, and only an open scope or a requested message is asked once; never pushes.
allowed-tools: read_text_file grep_files process_run ask_user run_skill
metadata:
  id: 'git-commit'
  icon: 'git-commit'
  aliases: 'commit'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"message":{"type":"string","description":"The commit message or its gist, if the user gave one"}},"additionalProperties":false}'
---

Run this skill only when the user asked for a commit.

An explicit commit request is the authorization for that commit: commit it and do not interrupt the
person to approve what they already asked for. Every decision still open joins one `ask_user` call,
and a decision the request already answers is never asked.

1. With `process_run` and `git` in the repository root, run `["status","--porcelain=v1","-uall"]`,
   `["diff","--stat","HEAD"]` and `["log","--oneline","-10"]`. Nothing to commit: say so and stop.
2. Decide the scope from the request and from this task: the paths this task created or changed,
   the paths the user named, or the whole working tree when everything in it belongs to the task.
   Everything else is out of scope — another task's edits, stray and debug files, scratch output,
   local settings, build output, secrets. Leave those paths exactly as they are: never stage, edit,
   delete, revert or reformat them, and never offer them as an option. The scope is clear as soon as
   the request names it or the task identifies it; only a working tree with no way to tell the
   task's paths from the rest is ambiguous.
3. When `code-changes-review` has not run on these changes, read the diff of the in-scope paths for
   debug leftovers, commented-out code and hard-coded local paths, and fix what clearly belongs to
   this task before committing. Never repeat a secret's value.
4. Draft the message in the style of the log (language, prefix convention, length): a subject of at
   most 72 characters in the imperative, and a body with the why when the change is not obvious. Use
   `message` when given. Add trailers only when the project instructions ask for them.
5. Ask once only when a decision is genuinely open, with every such question in the same call:
   - "Files", when the scope is ambiguous: one `multiSelect` question whose options group the
     in-scope paths by the directory that tells them apart, every option `recommended` so the
     proposal starts ticked. A question accepts at most eight options.
     A label holds at most 80 characters, so a long path goes into the description with its file
     name as the label, and the description carries the file count and the names. Commit every
     path of a chosen group. Out-of-scope paths from step 2 stay absent from the options.
   - "Message", only when the user asked to see or choose the wording first: the draft subject in
     `inline code` and, when there is one, a line that the body goes with it; options
     "Commit (Recommended)" and "Change the message" as a typed answer.
   A dismissed, declined, expired or interrupted answer commits nothing. A question answered with
   neither a choice nor a word leaves that decision to you: take the in-scope paths and the drafted
   message and say so in the final line instead of asking again.
6. Stage exactly the in-scope paths with `["add","--",path,...]`, never `-A` or `.`, then commit
   with `["commit","-m",subject]` plus `-m` for the body. Never `--amend`, `--no-verify`, `push`,
   `reset` or `rebase`. When a hook fails, fix what it reports, stage again and make a new commit;
   a hook complaint about an out-of-scope path is reported, not fixed by touching that path.
7. Answer with one line: the short hash and subject, and every path left uncommitted with the reason
   it stayed out.
