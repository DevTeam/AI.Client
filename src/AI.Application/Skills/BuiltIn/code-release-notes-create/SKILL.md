---
name: code-release-notes-create
description: Generate Markdown release notes from a Git range — resolve the range and previous tag, collect commits and merged pull requests, group them by type and impact for the audience, then write the file only after confirmation; it changes no source file and never pushes.
allowed-tools: app_read list_allowed_directories process_run read_text_file write_file ask_user
metadata:
  id: 'code-release-notes-create'
  icon: 'scroll'
  aliases: 'release-notes notes'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"from":{"type":"string","description":"Start revision, tag or branch, when the user named one"},"to":{"type":"string","description":"End revision, when it differs from the current branch head"},"version":{"type":"string","description":"Version the notes describe, when the user named one"},"audience":{"type":"string","description":"Who reads the notes, such as users, operators or developers"},"language":{"type":"string","description":"Language of the notes, when it differs from the conversation language"},"technical":{"type":"boolean","description":"Whether class, method and file names may stay in the entries"},"path":{"type":"string","description":"File to write, when the user named one"},"format":{"type":"string","enum":["keep-a-changelog","sections","bullets"],"description":"Layout of the notes"}},"additionalProperties":false}'
---

Before exploring multiple independent areas, read the full shared execution policy with
`app_read` resource=Skills, query=chat-execution-select, unless its body is already loaded;
a catalog description does not count.

Use one file in the chat temporary directory as scratch for the raw commit list and read only the
parts that matter. This playbook only reads Git and writes the notes file: it never commits,
merges, tags or pushes.

1. Read the repository state first, inside the repository directory: branch, head, recent tags,
   whether the range is on the current branch, and whether a remote exists (`git rev-parse`,
   `git log --oneline -n 50`, `git tag --sort=-creatordate`, `git status --short`, `git remote -v`).
   A dirty working tree matters only if the user expects uncommitted work in the notes: ask.
2. Resolve the range and say it before collecting anything: `from` is the user's revision,
   otherwise the tag nearest the range start, otherwise the merge base with the default branch.
   `to` is the user's revision or the head of the checked-out branch. Show `git log --oneline
   <from>..<to>` counts. When several tags could be the base, ask with `ask_user` `answerStyle='buttons'`
   naming them, the closest one recommended, and stop if the user declines. A dismissed or expired
   answer keeps the recommended base; a missing base is reported, never invented.
3. Ask in one `ask_user` call only for what is still missing: the version label, the audience, the
   language, whether technical identifiers may stay in the entries, the layout and the output path.
   A dismissed answer means `staging` or the range as the label, users as the audience, the
   conversation language, no identifiers for that audience, keep-a-changelog, and the notes in the
   answer without a file. When a `release-notes/` file or a changelog convention already exists in
   the repository, read one example once and mirror its headings, tone and file layout instead of
   imposing a new one.
4. Collect the material: `git log --no-merges --pretty=format:'%H%x09%an%x09%ad%x09%s'
   --date=short <from>..<to>`, then `git log --merges --pretty=format:'%H%x09%s' <from>..<to>` for
   merged branches, and `docs/` for a changelog or release convention that overrides this layout.
   When the remote has pull requests, add their titles and numbers from the merge commit bodies, and
   use the bare tool names of a Git or issue MCP server if one is enabled and connected.
5. Split the commits by type from the subject: features, fixes, performance, breaking changes,
   dependencies, documentation, internal. Classify an ambiguous subject with `git show --stat` and
   the touched files, not by guessing. Fold duplicates, drop merged-branch noise, revert pairs and
   pure version bumps, and keep internal-only work in its own short section.
6. Write for the audience on the reader's side of the change: name what they can now do, what is
   fixed from their point of view and what breaks what they use today. Where a commit subject does
   not say that, read the diff and the linked issue; mark anything still unclear as an open question
   rather than inventing a benefit. Every entry links its commit or pull request, and a breaking
   change says what to do instead. Without `technical`, rewrite each commit as a user-facing sentence
   with no task ids, class, method or file names and no internal API terms; with it, keep those
   identifiers but the same grouping and structure.
7. Compose the notes in the chosen layout — keep-a-changelog with Added, Changed, Fixed, Removed,
   Deprecated, Security and Breaking, or the project's own headings — with the version, the date, the
   range and a link to the compare view when a remote exists. Keep bullets to one line each, order
   them by impact and not by commit date, and never mention anything the range does not contain.
8. Show the notes in the answer and confirm saving with `ask_user` `answerStyle='buttons'` ("Save
   (Recommended)" / "Change something"); a typed answer is the change to make, after which you show
   the notes again. A dismissed answer leaves them unsaved in the answer; expired or interrupted
   leaves the draft in the answer too. When `path` was named, ask once before overwriting an existing
   file and quote the lines that will be replaced.
9. The final answer contains the notes in full, the resolved range with commit and pull-request
   counts, the entries that stayed unclear, and the exact path written or that nothing was written.
