# Skills

## Workspace skills

Store a repository skill in `.agents/skills/<name>/SKILL.md` at the root of a workspace or at any
directory that owns the procedure. AI.Client also recognizes `.claude/skills/` and `.github/skills/`.
When these directories contain the same name at the same level, AI.Client checks them in that order
and reports the duplicate. The file uses [Agent Skills](https://agentskills.io/specification) YAML
frontmatter and Markdown. It stays in the working copy alongside its `scripts/`, `references/`,
and `assets/`. Edits and branch or worktree changes apply on the next discovery.

Project Settings → Instructions controls **Include workspace skills**, independently of
the switch for instruction files. Discovery uses recursive project directory grants and skips
links and generated or dependency trees when browsing. The Skills drawer shows the source path,
scope, invocation switches and discovery diagnostics. Edit workspace skills in the repository.

The root skill catalog is offered at the start of a project turn. Referenced files and directories,
and paths subsequently used by the Host's file tools, add skills from their ancestor directories.
The composer's slash list and the counts beside it ask for the brief form of the catalog, which
carries names and descriptions but no SKILL.md body; the document is read when a skill is opened or
run. The Skills drawer reads `/api/projects/{projectId}/workspace-skills`, which answers with the
discovered workspace skills and the discovery diagnostics from one walk over the project's
directories.
The model receives names and descriptions until it invokes a skill. Use `targetPath` with
`mcp_app__skill_search`, `mcp_app__run_skill` or `app_read` to select a directory explicitly: an
explicit path answers on its own, with the skills of its ancestor directories, and the paths a run
noticed earlier are not consulted, so two subtrees of a monorepo never decide for each other.
Root and nested skills with the same name have distinct IDs. For example, the primary root's
`verify` is available as `/@root:verify` and has the short alias `/verify` when available.
`/src/Web:verify` addresses the nested version. A single-segment scope uses `/./Web:verify` and
additional roots have a root-specific prefix.
The composer stores the selected qualified ID. Selecting a name never changes an existing
application skill with that ID. `app_read resource=WorkspaceSkillDiagnostics` reports invalid and
shadowed definitions.

### Invocation

| Frontmatter | User | Model |
|---|---|---|
| Defaults | Yes | Yes |
| `user-invocable: false` | — | Yes |
| `disable-model-invocation: true` | Yes | — |
| Both restrictions | — | — |

`argument-hint` guides the user in the command list. Workspace skills accept the optional
`arguments` string and substitute `$ARGUMENTS` in the body when present. The inline playbook receives
the skill directory for resolving relative resources. `context: fork` uses an independent chat agent
with the subtask depth and tool policies of the parent run. It returns the outcome to the caller.
`allowed-tools` in a workspace file is metadata. Actual tool availability and approval use existing
AI.Client policies. Repository skills do not evaluate Claude shell-injection directives or register hooks.

## Application skills

The Host embeds read-only built-in skills at `src/AI.Application/Skills/BuiltIn/<id>/SKILL.md`. Editable application files live
under the Host data directory:

- `skills/user/<id>/SKILL.md` is available in every project.
- `skills/projects/<projectId>/<id>/SKILL.md` is available in that project.

When skills share an ID, the Project version takes priority in that project, followed by User
and Built-in. Built-in executor IDs are reserved. Older files using these IDs are skipped with a
warning. Workspace skills keep their qualified commands.

Open Settings → Skills for User customizations or the project's Skills drawer for Project
customizations. Select a built-in playbook or generic skill and choose **Customize** to copy its
full `SKILL.md` with the same ID. The editor shows the active version for that scope. The selected
version supplies the instructions, schemas and aliases. Turn off **Model invocation** to keep only
manual invocation, or turn off **Enabled** to disable the command without falling back to another
version. **Remove customization** restores the next version in the scope order. Internal background
assistant instructions continue to come from the bundled documents.

Both drawers use the same editor with the full SKILL.md. Edits and removals stay local and are written when the drawer
closes, and a failed save keeps the drawer open with "Discard changes". Saving checks the
`revision` field and atomically replaces one file; a stale revision returns a conflict. Changing
the `name` saves a new skill and deletes the old one. Built-in skills stay read-only. Project skills
are deleted with their project. A file is parsed and validated once per version of it: the catalog
is listed on every run, so a SKILL.md that has not changed — and a broken one that is skipped with a
warning — is not read and validated again until its write time or length changes. A save or a delete
of that file drops the cached copy straight away.

Frontmatter requires `name` (up to 120 characters) and `description` (up to 1024, the Agent Skills
limit, so it can list the phrasings routing matches), and both are enough: a document written for
another client loads as it is. The id is made from the name (`JIRA issue review`
→ `jira-issue-review`), and a name that is already an id is the id itself: the Agent Skills format
has no id field, so `name` is the one the file declares. An id follows the Agent Skills name rule:
1 to 64 lowercase letters, digits and hyphens, with no hyphen at either end and no two in a row,
and a digit may come first (`1c-tools`, `1c-code`). A readable title kept for another client is
longer than that limit, so only the id made from it is held to the rule. `parameters` falls back to the `arguments`
string; and a document that
declares tools without a `kind` is the playbook the calling model follows. Optional
`summary` (up to 120 characters) is the one line the brief catalog shows instead of cutting the
description: declare it when the description opens with context that reads poorly as a purpose. A
skill without one is shown by the first clause of its description, or by its first words when no
clause ends early, never mid-word. Optional `aliases` is a space-separated list of up to 8 short commands spelled like an id, except that an alias
may also end in `#` (`c#`), for example `aliases: compact` or `aliases: c# cs csharp`: typing one in full after `/` puts the skill first in the list. A JSON array is still
read, so a skill saved before the list became plain text keeps working. A row found
by an alias (in full, by its start, or by its letters in order, so `/coma` still finds it) leads with
the best matching `/alias`, highlighted, and names the skill after it; the chip keeps the name. Also,
`mcp_app__skill_search` and `app_read resource=Skills` find the skill by it. An alias never replaces the id,
which chips and `mcp_app__run_skill` still use. `kind` selects how the skill runs:

| kind | Runs in | Declares |
|---|---|---|
| `generic` (default) | an isolated model call without tools; the returned JSON is validated against `result` | optional `result`, no `tools` |
| `playbook` | the calling model's own turn, with its ordinary permission-checked tools | `allowed-tools` it uses, no `result` |
| `executor` | bundled code; only built-in skills | — |

A playbook names its tools on the Agent Skills line, space-separated (`allowed-tools: app_read read_text_file`);
a JSON array is accepted too, and the older `tools` array of this Host is still read, so a skill saved
before the field was renamed keeps working. A name in another client's syntax, such as `Bash(git:*)`,
is not a tool here and is dropped when the skill is saved, while the import keeps it as text.

A playbook run does no model call: `mcp_app__run_skill` validates the arguments and returns
`output.instructions` (the body after the frontmatter), the arguments, the declared tools and
`output.context` with the current project, chat and branch ids, which the model cannot see
otherwise. At most 20,000 characters of the body are sent; a longer one is cut on a line break and
says so in the text, and every body ends with where the whole skill is read
(`app_read resource=Skills` with the id), because a later request may compact a long tool result to
its beginning and end. The model then follows the steps in the same turn. The run pins the declared `allowed-tools`
so they are in the next step's schema without a `tool_search`; it does not grant anything. A skill's text cannot grant directory access or other
application permissions, and every write still goes through tool approval.

## Import and export

The Skills drawer (User and Project) has Import and Export in its header, built like the ones for
MCP servers and connections: each is a page laid over the drawer's list, and what is imported
joins the editor's unsaved edits, so closing the drawer saves it and "Discard changes" drops it.
The selected skill's Copy action copies its SKILL.md.

- **Export** lists the scope's own skills, all ticked; built-in skills are left out because every
  installation has them. One skill copies and saves as its SKILL.md (`<id>.SKILL.md`). Several copy
  as JSON, `{"skills": {"<id>": "<SKILL.md>"}}`, and save as a `.zip` with `<id>/SKILL.md` per
  skill, the Agent Skills folder layout. The `revision` line is this Host's bookkeeping and is
  dropped; a switched-off skill carries `enabled: false`.
- **Import** takes the clipboard, text pasted into the page, Ctrl+V or a file dropped on the
  drawer, or a loaded `.md`, `.json` or `.zip`. JSON may be that map, an array of SKILL.md strings,
  or objects with `content` and an optional `enabled`. An archive is searched for `SKILL.md` in any
  folder; the other files of a skill's folder (scripts, references, assets) are not imported and
  the preview says how many were left. `__MACOSX` entries are ignored.
- **Matching is by id**, which names the skill's file. A new id is added, an identical skill is
  Unchanged, and a different one offers Replace, Keep both (added as `<id>-2` and `Name (2)`) or
  Skip. Importing over a built-in playbook or generic skill offers **Customize** and starts
  with **Skip** selected. A reserved executor ID can only be kept as a numbered copy.
- **Skills written for other clients** usually have only `name` and `description`. The import
  makes the id from the name (`PDF tools` → `pdf-tools`), adds `kind: playbook` and empty
  `parameters`, joins a folded or literal YAML description into one line and takes quotes off the  name and description; the row says what was added. `allowed-tools` is kept as written: a name in
  this Host's spelling pre-approves that tool, and one in another client's syntax, such as
  `Bash(git:*)`, is text only and the row says so. Documents without a description, with an invalid id, of kind
  `executor` or longer than 48,000 characters are listed as not imported, with the reason.
  The `skill-import` playbook remains the way to find, adapt and test a skill from a repository.

## Naming

- `id` is `<domain>-<action>[-<object>]` in lowercase kebab case. The domains are `chat`,
  `project`, `memory`, `skill`, `instructions`, `code`, `git`, `devops`, `qa`, `debug`, `doc`,
  `disk`, `mermaid`, `svg`, `settings`, `mcp`, `mcpb` and `team`; a new area gets a new domain. The
  action is a verb: create, rename, compact, fork, add, remove, review, save, edit, suggest,
  implement, fix, run, commit. Every id also follows the Agent Skills name rule — 1 to 64
  lowercase letters, digits and hyphens, with no hyphen at either end and no two in a row — so a
  User or Project skill may start with a digit (`1c-tools`); the `<domain>-...` form is the
  convention for bundled skills, whose first segment is checked against the domain list.
- `name` is the id in words with the first letter capitalized (`project-directory-add` →
  "Project directory add"), so the `/` list groups skills by domain. An abbreviation keeps its
  official spelling: `qa-plan` → "QA plan", `devops-ci-create` → "DevOps CI create",
  `svg-create` → "SVG create", `mcp-import` → "MCP import", `code-run-csharp` →
  "Code run C#". The file declares the `name` line as the id itself, which is what the Agent Skills
  format requires and what makes a skill file portable to another client; the readable title is
  made from the id by `SkillNames.Title`, so both stay in step. The format has no id field, so
  `name` is the only place an id comes from: `SkillNames.IdFromName` keeps a name that is already
  an id and turns a title into one ("PDF tools" → `pdf-tools`), and a file written for another
  client is kept with its title as the name it is shown by.
- `description` is one sentence that starts with a verb, leads with the task the skill is for and
  names every side effect. The model chooses from the catalog by it.
- Playbooks confirm every change with `ask_user` unless the exact value came from the user, put
  the recommended option first with " (Recommended)", say what a dismissed, expired or
  interrupted question does, and end with a one-line report without ids or revisions. They ask
  only for decisions the request leaves open, and every open question of one operation goes into
  a single `ask_user` call: a fact the repository or the files already show is reported, not asked.
  The Git playbooks follow this: an explicit commit is committed without a question, unrelated
  paths are never touched, a merge, rebase, cherry-pick or revert asks once how to integrate,
  whether to flatten a history with merge commits and whether conflicts may be resolved
  automatically, and worktree work ends with one question about removing the clean, integrated
  worktree together with its branch or keeping it.
- A playbook that can start a process never stops, kills or restarts one it did not start:
  another chat's tests or build, an IDE, a service. A timeout, a hang, a locked file and an earlier
  approval for other work are not permission — the playbook reports the process holding the file
  and names it, because freeing it is the user's decision. For a process the playbook itself
  started it names that exact process or PID in `ask_user` and acts only on an explicit affirmative
  answer, while a declined, dismissed, expired or interrupted answer leaves the process running. A
  playbook that waits on a process rather than ending it still follows the same rule.

`BuiltInSkillCatalogTests` checks the naming of every bundled skill.

No bundled playbook offers to delete the chat it ran in. The application deletes a chat only when
the user asked for it. `chat-schedule-delete` is the one skill that can delete a chat, because the
user asks for that by name there, and it keeps the chat unless the answer is a clear yes. A skill
whose answer is the deliverable (`chat-summary`, a review, a draft) obviously does not offer it,
and `chat-compact` deliberately keeps the old chat. `chat-summary` still says in its steps that it
never offers it, because its answer is the deliverable and it is the safe testing example.

Every data-changing playbook is silent about removing the chat it ran in, for the same reason: a
run cannot delete that chat. The messages the turn persists before and after every tool call move
the chat's revision past any value a delete could send, so the revision check in
`ChatRunDispatcher.DeleteChatAsync` refuses the write as a conflict no retry can converge.
Deleting a different, explicitly named chat is unaffected: `chat-archive` and
`chat-branch-cleanup` keep working on chats they did not start in, and `chat-schedule-delete`
deletes a chat the user asked for by name.

## Built-in skills

| id | What it does | Tools |
|---|---|---|
| `chat-rename` | Names a new chat from its first message, or renames one on request (executor) | — |
| `chat-reply-suggest` | Drafts the user's next message to the last answer of a branch for the composer (executor) | — |
| `skill-route` | Picks the skills and first tools for the message that starts a turn (executor); Settings → Chat turns it off | — |
| `chat-tool-risk-assess` | Judges one pending tool call for the chat's "Approve for me" mode (executor); see [security](06-security.md#chat-approval-mode) | — |
| `chat-compact` | Summarizes the chat and continues in a new chat that starts from the summary, and opens it | `app_chats`, `app_runs`, `app_navigate` |
| `chat-context-compact` (`/compact`) | Replaces the finished work of the current turn with a model-only summary, or undoes it | `context_compact` |
| `chat-plan` (`/todo`, `/progress`) | Keeps a visible weighted progress checklist for a multi-step task while doing it; every loaded playbook of three or more steps keeps one too; see [plans](37-chat-plans.md) | `plan_update` |
| `chat-fork` | Starts a branch from an earlier user message with a new prompt, and opens it | `app_runs` Fork, `app_chats` RenameBranch, `app_navigate` |
| `chat-summary` | Summarizes this or another chat; read-only, the safe example for testing skills | `app_read` |
| `chat-continue-cli` (`/continue-session`) | Recovers the state of a Claude Code or Codex session from its own transcript — goal, decisions, touched files, commands and open tasks — verifies it against the working tree and continues the work here without repeating what is done; reads only | `list_directory`, `grep_files`, `read_text_file`, `process_run`, `ask_user`, `run_skill` |
| `chat-branch-cleanup` | Deletes branches the user picks; never the main or current branch | `app_chats` DeleteBranch |
| `chat-schedule-create` | Turns this or a new chat into a scheduled chat, asking through `ask_user` pickers for every missing time, success, retry and cleanup rule, and allowing the chat tools and directories its runs need so a run never waits for a person | `app_read`, `app_schedule`, `app_chats`, `app_security`, `ask_user`, `app_navigate` |
| `chat-schedule-edit` | Changes, pauses or resumes a schedule, asking only for values not named, and re-allowing what a changed task needs | `app_read`, `app_schedule`, `app_security`, `ask_user`, `run_skill` |
| `chat-schedule-delete` | Removes the schedule (keeping the chat), pauses it, or deletes the chat, after one confirmation | `app_schedule`, `app_read`, `app_chats`, `ask_user` |
| `chat-schedule-run` | In a scheduled run branch carries out the task, checks the success criteria and reports the outcome; elsewhere starts a run now. The dispatcher attaches it to every run | `app_schedule`, `app_read`, `ask_user`, `tool_search` |
| `project-create` | Creates a project from picked directories with a suggested name and access, creates its first chat, submits the requested work there and opens it | `app_projects`, `app_security`, `app_chats`, `app_runs`, `app_navigate` |
| `project-configure` (`/project-setup`) | Interviews for the current project's domain and goals, remembers durable facts, and coordinates selected access, MCP, skill and recurring-chat setup | `app_read`, `ask_user`, `skill_search`, `tool_search`, `run_skill` |
| `project-rename` | Offers three names that keep the current meaning and applies the chosen one | `app_projects` Update |
| `project-describe` | Drafts a description from the project's README and manifests | `app_projects` Update |
| `project-directory-add` | Grants more directories, read-only or read-write | `app_security` AddDirectoryGrant |
| `project-directory-remove` | Revokes grants the user picks | `app_security` RemoveDirectoryGrant |
| `project-security-review` | Reviews grants, servers and tool policies; changes nothing | `app_read` |
| `project-done-define` (`/dod`) | Writes or changes the project's definition of done in the project instructions: scoped checks a tool can make, which plans take as their criteria; see [plans](37-chat-plans.md#criteria-of-done) | `app_read`, `app_instructions`, `ask_user`, read-only file tools |
| `memory-save` | Saves a fact, updating a matching entry instead of duplicating it | `app_memory` |
| `memory-review` | Merges duplicates and drops stale entries the user approves | `app_memory` |
| `memory-forget` | Deletes matching entries after showing them | `app_memory` |
| `skill-create` | Interviews the user, drafts SKILL.md by these conventions and saves it | `app_skills` |
| `skill-edit` | Changes a User or Project skill after the user reviews the change | `app_skills` |
| `skill-from-chat` | Turns the workflow of the current chat into a playbook | `app_skills` |
| `instructions-edit` | Changes the project instructions with the smallest edit | `app_instructions` |
| `code-feature-implement` | Implements a change end to end: baseline `git status`, explore, plan, edit, build and test, remove leftovers, summary; never commits | file tools, `process_run` |
| `code-bug-fix` | Reproduces a bug, finds the root cause, adds a failing test, fixes it and reruns the tests | file tools, `process_run` |
| `code-tests-run` | Finds the project's test command, runs it and reports each failure; offers `code-bug-fix` | `process_run`, `run_skill` |
| `code-changes-review` | Reviews uncommitted changes for stray files, secrets, debug leftovers and unrelated edits; cleans up what the user picks | `process_run`, `edit_file`, `delete_file` |
| `code-plan` | Researches a change and produces alternatives, affected files, implementation steps and acceptance checks; changes nothing | file readers, `process_run`, path picker |
| `code-explain` | Traces selected code, callers and data flow and explains behavior with source references; changes nothing | file readers, `process_run`, path picker |
| `code-refactor` | Improves structure while preserving behavior and public contracts, then verifies the change | file tools, `process_run`, path picker |
| `code-tests-add` | Adds meaningful behavior, boundary and regression tests using the existing framework and runs them | file tools, `process_run`, path picker |
| `code-build-fix` | Reproduces and fixes compiler, build and analyzer diagnostics, then follows residual errors | file tools, `process_run`, path picker |
| `code-review` | Reviews selected code, working-tree changes, branches or commits for correctness and compatibility; changes nothing | file readers, `process_run`, path/branch/commit pickers |
| `code-performance-optimize` | Measures a bottleneck, makes a focused optimization and compares equivalent before/after runs | file tools, `process_run`, path picker |
| `code-dependencies-update` | Updates chosen package versions and lockfiles, adapts APIs and verifies compatibility | file tools, `process_run`, path picker, version choices |
| `code-security-review` | Traces trust boundaries and reports supported vulnerabilities and mitigations; changes nothing | file readers, `process_run`, path picker |
| `code-docs-update` | Updates documentation and examples from inspected behavior and verifies applicable links/examples | file tools, `process_run`, path picker |
| `code-release-notes-create` (`/release-notes`) | Resolves a Git range and its previous tag, collects commits and merged pull requests, groups them by type and impact for the reader and writes the notes only after confirmation; never commits, tags or pushes | `process_run`, `read_text_file`, `write_file`, `ask_user` |
| `doc-edit-text` (`/edit-text`) | Edits a post, article or document for correctness, clarity, structure and voice with a quoted diagnosis, a change log and measured before/after numbers; keeps the author's voice, invents nothing and writes a file only after confirmation | `read_text_file`, `cs_run`, `write_file`, `edit_file`, `ask_user` |
| `devops-ci-create` | Creates and validates CI workflows with the existing platform, checks, caches and artifacts; does not trigger remote jobs | file tools, `process_run`, `ask_user` |
| `devops-ci-fix` | Diagnoses failed CI jobs and repairs their demonstrated pipeline cause; remote reruns require explicit authorization | file tools, `process_run`, `ask_user` |
| `devops-container-create` | Creates a Dockerfile/ignore rules, builds a local image and verifies isolated startup; never pushes images | file tools, `process_run`, `ask_user` |
| `devops-compose-configure` | Configures and validates a local multi-service stack with networks, persistence, secrets references and health checks | file tools, `process_run`, `ask_user` |
| `devops-config-review` | Reviews effective environment configuration, precedence, missing values, contradictions and secret exposure; changes nothing | file readers, `process_run`, `ask_user` |
| `devops-release-prepare` | Prepares version/notes, packages and checksums with the existing release targets and verifies artifacts; never publishes | file tools, `process_run`, Git pickers |
| `devops-deploy` | Prepares a concrete rollout/recovery plan, applies an authorized deployment to an explicit target and verifies health | file tools, `process_run`, environment/service/artifact choices |
| `devops-rollback` | Selects an actual previous release, checks data/configuration compatibility, performs an authorized rollback and verifies recovery | file tools, `process_run`, release/environment choices |
| `devops-incident-diagnose` | Correlates bounded logs, metrics and recent changes, reports supported causes and a recovery plan; changes nothing | file readers, `process_run`, environment/service choices |
| `devops-observability-configure` | Configures and tests useful logs, metrics, tracing, health checks and alerts; remote settings/notifications need specific authorization | file tools, `process_run`, `ask_user` |
| `devops-infrastructure-change` | Edits and validates existing IaC, generates the actual plan/change set and applies only authorized reviewed changes | file tools, `process_run`, environment/workspace choices |
| `devops-backup-verify` | Checks backup metadata/integrity and verifies restoration at an explicitly isolated authorized destination; never overwrites live data | file tools, `process_run`, backup/destination choices |
| `disk-review` (`/disk`) | Measures what fills a Windows drive, separates safe deletions from moves onto another disk with their cost in speed, and applies only the actions the user confirms one at a time, then reports the freed space | `process_run`, `trigger_wait`, `ask_user` |
| `qa-plan` | Creates a risk-based QA plan with scope, layers, dependencies, environments and exit criteria | file readers, `process_run`, `ask_user` |
| `qa-acceptance-define` | Defines observable acceptance criteria and identifies unresolved requirements | file readers, `ask_user` |
| `qa-cases-create` | Produces traceable positive, negative and boundary test cases with setup and cleanup | file readers, `ask_user` |
| `qa-exploratory-test` | Runs a bounded exploratory session and reports actual observations and reproducible defects | file readers, `process_run`, `tool_search`, `ask_user` |
| `qa-ui-test` | Checks rendered UI states and interactions through an available browser or test runner | file readers, `process_run`, `tool_search`, `ask_user` |
| `qa-api-test` | Checks actual API responses, authorization and effects against the contract | file readers, `process_run`, `tool_search`, `ask_user` |
| `qa-e2e-create` | Adds and runs stable integrated journey tests using the existing framework | file tools, `process_run`, `tool_search`, `ask_user` |
| `qa-regression-run` | Selects and runs regression checks based on actual changes and affected contracts | file readers, `process_run`, `tool_search`, Git pickers |
| `qa-test-data-prepare` | Creates deterministic synthetic fixtures and loads them only into an authorized isolated target | file tools, `process_run`, `tool_search`, `ask_user` |
| `qa-accessibility-review` | Reviews actual semantics, keyboard/focus behavior and accessibility findings | file readers, `process_run`, `tool_search`, `ask_user` |
| `qa-compatibility-test` | Executes the available supported platform matrix and records unavailable combinations | file readers, `process_run`, `tool_search`, platform choices |
| `qa-bug-report` | Writes a reproducible defect report with expected/actual behavior, evidence and impact; never submits an issue | file readers, `ask_user` |
| `qa-failures-triage` | Diagnoses failed or flaky tests using bounded reruns and evidence; changes nothing | file readers, `process_run`, `tool_search`, `ask_user` |
| `qa-release-assess` | Assesses a specific release candidate against actual gates, defects and remaining risks | file readers, `process_run`, Git pickers |
| `mermaid-create` | Create a Mermaid diagram from the user's explanation or inspected sources, selecting a compatible type and returning source or requested documentation edits. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-flowchart` | Create a Mermaid flowchart of an inspected algorithm, process or decision tree with labeled outcomes and compatible syntax. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-sequence` | Create a Mermaid sequence diagram of an actual interaction with ordered participants, messages, alternatives and error paths. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-class` | Create a Mermaid class diagram from actual type contracts with relevant members, inheritance and supported relationship notation. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-state` | Create a Mermaid state diagram of a lifecycle with verified transitions, events, initial states and terminal outcomes. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-er` | Create a Mermaid entity relationship diagram from schemas or models with verified attributes, keys and relationship cardinalities. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-architecture` | Create a Mermaid architecture view with verified service boundaries and connections, using target-supported syntax or a clear flowchart fallback. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-gantt` | Create a Mermaid Gantt schedule from supplied dates, durations and dependencies without inventing commitments or completion status. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-mindmap` | Create a Mermaid mindmap from concepts or an inspected outline with a clear hierarchy, consistent indentation and supported styling. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-create-gitgraph` | Create a Mermaid GitGraph of an actual or proposed branching workflow without changing repository history or fabricating commit ancestry. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-edit` | Edit an existing Mermaid diagram for requested content or layout changes while preserving unrelated documentation and meaning. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-fix` | Fix a Mermaid syntax or rendering failure using the actual source, diagnostic and target runtime while preserving the intended diagram. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-review` | Review a Mermaid diagram for syntax, source fidelity, readability, accessibility and target compatibility without editing project files. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `mermaid-export` | Export a Mermaid source to requested SVG, PNG or PDF using an available compatible renderer, preserving source and verifying the actual artifact. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create` | Create an editable SVG image from the user's description, choosing suitable vector geometry and delivering a complete preview or requested files. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-icon` | Draw original SVG icons with consistent geometry, optical alignment and readable details at the intended small sizes. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-illustration` | Draw an original SVG illustration or vector painting with deliberate composition, layered shapes, color and editable detail. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-schematic` | Draw an SVG schematic with verified components, labeled connections and precise layout without inventing system or engineering facts. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-diagram` | Draw a precise SVG diagram of relationships, flows or structure with source-based meaning, readable labels and clear connectors. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-chart` | Draw an SVG data chart from supplied values with honest scales, units, labels and a readable visual encoding. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-infographic` | Draw an SVG infographic with a clear information hierarchy, accurate supplied facts and readable typography. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-logo` | Draw an original SVG logo or wordmark with a recognizable silhouette, coherent lettering and usable monochrome variants. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-pattern` | Draw a reusable SVG pattern or ornament with deliberate tile geometry, palette and verified seamless repetition. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-animation` | Create a script-free SVG animation with a usable static fallback and target-aware motion verification. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-create-sprite` | Create an SVG symbol sprite from requested icons with stable unique IDs, preserved geometry and a complete usage preview. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-edit` | Edit an existing SVG image for requested visual changes while preserving unrelated geometry, references and consumers. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-fix` | Fix an SVG parsing, geometry or rendering defect using the actual source and target while preserving intended artwork. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-optimize` | Optimize SVG source size or rendering cost with measured before-and-after results while preserving appearance and consumer contracts. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-review` | Review SVG source and rendered output for correctness, readability, accessibility, portability and unnecessary complexity without editing files. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `svg-export` | Export an SVG image to requested PNG, WebP, JPEG or PDF with an available renderer, explicit dimensions/background and verified output. | file tools/readers, `process_run`, `fetch`, `tool_search`, `ask_user` |
| `git-commit` | On request only: commits the paths that belong to the task, leaving unrelated and stray paths untouched; an explicit request is committed without a question and only an open scope or a requested message is asked once; never pushes | `process_run`, `ask_user` |
| `git-commit-message-suggest` | Drafts a message for staged/local changes or selected commits; changes nothing | `process_run`, `ask_user` commit picker |
| `git-rebase` | Rebases the current branch onto a selected branch, keeps a recovery ref and pauses at conflicts; asks once, before anything moves, whether rebasing is the right way to integrate and whether a range containing merges should be flattened | `process_run`, `ask_user` branch picker |
| `git-merge` | Merges a selected branch into the current branch, keeps a recovery ref and pauses at conflicts; one card asks whether to rebase first when the target moved ahead, whether a history with merges should stay flat and whether conflicts may be resolved automatically | `process_run`, `ask_user` branch picker |
| `git-rebase-auto` | Rebases and resolves compatible conflicts, checking each continuation; asks the same integration and flattening questions once, and asks when intent is ambiguous | branch picker, file tools, `process_run` |
| `git-merge-auto` | Merges and resolves compatible conflicts, then checks the result; asks the same integration and flattening questions once, and asks when intent is ambiguous | branch picker, file tools, `process_run` |
| `git-conflicts-resolve` | Resolves an existing operation's conflicts and continues authorized work after checks; also handles stash conflicts | file tools, `process_run`, `ask_user` |
| `git-history-review` | Reviews selected branches or commits and their diffs; changes nothing | branch/commit pickers, `process_run` |
| `git-cherry-pick` | Applies one or several selected commits in agreed order; keeps a recovery ref, pauses at conflicts and asks once whether conflicts may be resolved automatically | commit picker, `process_run` |
| `git-revert` | Undoes selected commits with new commits in agreed order; keeps a recovery ref, pauses at conflicts and asks once whether conflicts may be resolved automatically | commit picker, `process_run` |
| `git-stash` | Saves local work or applies a selected stash, retaining the stash until restoration is verified | `process_run`, `ask_user` |
| `git-manage-worktree` | Creates a local branch in an isolated worktree, asking once when the checkout carries uncommitted work, or finishes with it after integration: remove the clean worktree with its branch, keep the branch, or keep both | `process_run`, directory checks, `ask_user` |
| `debug-logs-analyze` (`/logs`) | Reads logs over a window resolved against the host's clock, including rolled and compressed files; reports the causal chain, gaps, and whether verbosity and retention were enough, with a targeted increase; changes nothing | file readers, `zip_read`, `process_run`, `trigger_wait`, `run_skill` |
| `debug-trace-analyze` (`/trace`) | Finds the critical path and the failing or slow span in distributed or runtime traces, noting sampling gaps; changes nothing | file readers, `zip_read`, `process_run`, `run_skill` |
| `debug-stacktrace-analyze` (`/stacktrace`) | Orders the exception chain, maps frames to the source of the revision that ran and explains the root cause with a suggested fix; changes nothing | file readers, `process_run`, `run_skill` |
| `debug-dump-analyze` (`/dump`) | Analyzes crash, hang and memory dumps with installed debuggers and matching symbols; a new capture of a live process needs an explicit yes | file readers, `process_run`, `ask_user`, `run_skill` |
| `debug-memory-analyze` (`/memory-leak`) | Diagnoses why a running .NET process grows its memory: measures it over time, separates a managed leak, allocation pressure, native memory and normal retention, then proves the growing types on a heap dump; changes nothing and never restarts or stops the process | `process_run`, `trigger_wait`, `cs_run`, file readers, `ask_user`, `run_skill` |
| `debug-logging-configure` (`/log-level`) | Works out the effective levels, sinks and rolling policy, raises or restores chosen categories with matching retention after confirmation and records how to revert | file readers, `edit_file`, `process_run`, `trigger_wait`, `ask_user` |
| `settings-add-connections` | Discovers models from API URLs and adds or merges Connections by URL + model, preserving credentials and unrelated settings; offers comparison | `app_read`, `app_security`, `ask_user`, `run_skill` |
| `settings-transfer` (`/transfer-settings`) | Finds default, custom and IDE data directories. Previews and copies selected Connections, MCP servers, access rules, skills, chat automation or desktop preferences while preserving existing destination values | `cs_run`, `list_allowed_directories`, `list_directory`, `get_file_info`, `ask_user`, `app_read`, `app_security`, `app_skills` |
| `settings-sync` (`/sync-settings`) | Compares selected settings between two data directories and applies chosen updates in the specified direction. Repeating the same comparison reports whether any changes remain | `run_skill`, `ask_user` |
| `settings-review-connections` | Compares selected Connections with bounded synthetic tasks, reports quality, measured run time and errors, then applies approved defaults, subtask pools or cleanup | `app_read`, `spawn_subtask`, `subtask_wait`, `subtask_stop`, `app_security`, `app_projects`, `app_chats`, `ask_user` |
| `settings-select-connection` | Selects an enabled connection for the global default, current project/chat or subtask pool; can restore project/chat inheritance | `app_read`, `app_security`, `app_projects`, `app_chats`, `ask_user` |
| `settings-create-theme` (`/theme`) | Builds a colour theme from a description, a mood, a brand colour or an image, previews it live, fixes readability and saves it once the user agrees | `app_theme`, `ask_user` |
| `settings-improve-theme` (`/tweak-theme`) | Adjusts a saved theme or the one in use from short instructions (warmer, softer, more readable), previews each step and saves it in place or as a copy | `app_theme`, `ask_user` |
| `settings-rules-configure` | Lists, adds, changes or removes command rules: `process_run` by the command it runs, the file tools by the paths they change, globally, for the project or for the chat; prefers the narrowest pattern and adds an Allow only when asked | `app_read`, `app_security`, `ask_user` |
| `mcp-import` (`/mcp`) | Finds an external MCP server by source, name or capability, configures its dependencies and settings, verifies discovery and reports whether its tools can be called in this run; testing and skill creation need the user's agreement | `app_read`, `tool_search`, `fetch`, `app_security`, `app_navigate`, `ask_user`, `run_skill`, `skill_search`, `app_skills`, `app_chats`, `app_runs`, file readers, `process_run` |

Code skills take their scope from the request or optional `paths`; only ambiguous scope opens
the file/directory picker. A picked file returns in `other`, several directories in `paths`;
selection never grants access. All ten specialized code skills have their own SVG icon in the
shared picker. Their optional inputs also allow automatic playbook loading by the turn router.
The router prefers a specific code workflow and switches from a read-only plan/review to the
appropriate implementation skill when the user asks to carry it out.

Planning, explanation, correctness review and security review produce complete reports without
editing source. The mutating skills preserve existing work, perform the requested changes without
a redundant blanket confirmation, and clarify only new scope or consequential decisions. They
do not commit, push, deploy or run database migrations. Refactoring preserves behavior; test
creation checks observable contracts; build repair addresses causes rather than suppressing
diagnostics; performance claims require comparable measurements; dependency versions are checked
against the configured registry and official migration notes; documentation follows actual code.

DevOps skills use the configured tools/providers and existing runbooks; no connector, CLI or
credentials are assumed to be available. Scope uses the file/directory picker when ambiguous;
environments, services and immutable artifact versions use ordinary `ask_user` options discovered
from real configuration or permitted queries, with at most eight options per question. Release
source branches/commits use the Git pickers. Exact choices already supplied bypass questions;
an unanswered required target never defaults to production. Every DevOps skill has a dedicated
SVG icon in the shared picker, and `devops` is a skill domain.

Config review and incident diagnosis are read-only. Local CI/container/stack/release preparation
produces verifiable files/artifacts without implicitly publishing or deploying them. Operational
changes first prepare the concrete account/context, target, artifact/resources, commands, checks
and recovery; missing authorization is requested after preparation, and exact existing
authorization is not requested twice. Rollback checks schema/data compatibility instead of
assuming a binary rollback reverses migrations. IaC uses the actual reviewed plan/change set and
checks for drift before applying. Backup restoration is tested only in an explicitly isolated
destination. Observability tests do not notify real recipients without authorization. Results
distinguish configuration preparation, submitted operations and verified completion.

QA skills use file/directory pickers for ambiguous scope and Git branch/commit pickers for an
unspecified source revision; supplied values bypass selection. Environments, accounts, scenarios
and platforms use ordinary `ask_user` choices from available evidence. They discover browser/API
tools through `tool_search` or use the project's existing runner; missing access/tools block the
affected check. Source inspection alone never proves rendered behavior or a passing runtime check.
Every QA skill has its own SVG icon in the shared picker, and `qa` is a skill domain.

Planning, criteria, cases, bug reports and release assessments produce chat reports. E2E creation
and test-data preparation may edit the requested tests/fixtures while preserving product behavior.
Execution uses exact authorized environments and disposable synthetic data; live deletion,
charges or messages to real recipients require the corresponding authorization. Cleanup touches
only task-owned records. Results identify the actual revision/environment and distinguish passed,
failed, blocked and not-run checks. No discovered tests, an unavailable platform or a pending run
is not a pass; a passing retry does not erase a flaky failure. Release readiness assesses evidence
and risks without implicitly publishing, deploying or waiving a quality gate.

Debug skills explain a failure from its evidence: logs, traces, stack traces and dumps. Each has its
own SVG icon in the shared picker, and `debug` is a skill domain. They take "now" from the host
clock through `process_run` rather than from the model's sense of the date, resolve relative
windows ("last hour") against it with explicit offsets, and compare it with the newest entry, so a
log that stopped writing is a finding rather than a quiet gap. Timestamps without an offset are
attributed to the zone of the process that wrote them, and clock skew between machines is checked
before correlating. Logs are read as a rolling set: the configured file template, numbered,
date-stamped and compressed siblings ordered by the timestamps inside them, and the retention
limits that may already have discarded part of the window. Reads stay bounded (search, then
`head`/`tail` excerpts), and compressed files are expanded only into chat scratch.

Every analysis ends with a verdict on whether the data was enough: the levels actually written per
category, the effective minimum level after overrides, sampling, and the retention at the observed
write rate. When it was not, the skill proposes the smallest increase: named categories, one level
step, a duration, the expected volume, a retention change so the faster roll does not evict the
evidence, the extra sensitive data and the revert. Only `debug-logging-configure` applies it, after
an `ask_user` confirmation; it leaves the original value and end time beside the changed key,
relies on reload-on-change where the framework has it, and never restarts a process it did not
start. The analysis skills change nothing; dumps and traces stay local because they contain process
memory and request data, and capturing a new dump or trace of a live process names the process and
waits for an explicit yes. Missing debuggers, converters or symbols leave that part unverified
instead of being installed. A cross-service incident still belongs to `devops-incident-diagnose`,
and a fix to `code-bug-fix`.

Mermaid skills return a complete fenced diagram in chat by default, editing documentation/source
files only within the requested scope. Each has a dedicated SVG icon in the shared picker.
They inspect the target version/build and fetch official syntax documentation; current upstream
features are not assumed to exist in the host. General creation covers types beyond the specialized
flowchart, sequence, class, state, ER, architecture, Gantt, mindmap and GitGraph workflows.
Editing preserves unrelated content, repair preserves meaning, review is read-only, and export
uses an actual available compatible renderer without implicitly installing tooling.

Validation distinguishes parsing, rendering and visual inspection. Missing tools leave checks
unverified. Diagrams preserve host security settings, use accessible descriptions where supported,
and do not upload private source to an external editor. GitGraph is a visualization workflow:
branch/commit selection uses the existing Git pickers without executing history operations.
See the [Mermaid skill guide](mermaid-skills.md) for official references and workflow details.

SVG skills draw original editable vector artwork and return a complete `svg` fenced document
in chat unless file delivery is requested or needed by the existing implementation task.
They cover icons, illustrations/paintings, schematics, precise diagrams, charts, infographics,
logos, patterns, script-free animation and symbol sprites, plus editing, repair, measured
optimization, read-only review and actual export. Each has a dedicated SVG icon in the picker.
Files/directories use the existing scope pickers; known values bypass questions.

Chat SVG is an image context that does not inherit application theme/currentColor. Artwork uses
explicit colors/backgrounds with a namespace, useful viewBox, valid XML and local references.
Skills distinguish XML validation, compatible rendering and visual inspection. They preserve
host restrictions, require no external resources, and report unavailable checks honestly.
Animation needs real motion/fallback verification; optimization preserves accessibility and public
IDs; export verifies actual format, dimensions and background. Review changes no project files.
See the [SVG skill guide](svg-skills.md) for workflow details and official references.

Git skills use the [Git pickers in ask_user](19-ask-user.md#git-pickers) when the user has not named
the branches or commits. Explicit values from the request bypass selection. History operations
check for local work and ongoing operations first, and do not silently stash, discard changes or
push. The automatic conflict variants inspect base/ours/theirs and preserve compatible intent;
they do not blanket-select a side or skip commits to make an operation pass. Ambiguous conflicts
leave the operation paused for a user decision. Every Git skill has an icon; rebase, automatic
rebase and automatic merge also have dedicated icons in the shared icon picker.

Connection discovery is available through `app_read resource=ConnectionModels`: `query` is a new
OpenAI-compatible Base URL (without authentication); `resourceId` alone selects a saved connection
and uses its URL and stored credential on the Host. Combining an id and a URL is rejected, so a
stored key cannot be redirected. The result is the ordinary paged read result with model ids,
display names and owner tags. Discovery uses the same resolver and 15-second ceiling as the editor;
it does not create a Connection or prove completion support. Keys needed by new Connections are
entered in Settings → Connections; the playbooks do not ask for secrets in chat.

`mcp-import` keeps its source catalog in the skill text rather than in application services: the
Official MCP Registry, the MCP reference implementations and the OpenAI plugin MCP configurations.
The registry searches a substring of server names only, so a capability discovery falls back to
public GitHub repository search, and a repository found there is a candidate rather than an
endorsed server. Two limits shape the playbook. First, a run's tool catalogue is fixed when the run
starts, so a server saved or enabled during the run is discovered but not callable in it; the
playbook checks this with at most two `tool_search` calls and offers a new chat or an application
restart instead of looping. Second, a server definition is global, so a Stdio candidate is proven
by an actual call before it is saved — the launcher is read, not only the manifest, because a
launcher that joins arguments into a shell string works on one platform and fails on another.
Prerequisites include non-runtime binaries, and "not found" stays apart from "cannot be checked"
when a directory is outside the project grants. Secrets never go into arguments, URLs or ordinary
environment values; the settings editor collects them. The report keeps discovery and functional
calls as separate verdicts.

The comparison uses explicit connection ids in `spawn_subtask`, one bounded task per candidate and
at most two small suites per candidate. Each launch returns immediately; `subtask_wait` collects
its outcome. Its `elapsedMilliseconds` measures the whole delegated run,
including application overhead and tool calls, on successes and failures. Cost stays unknown
unless token prices or reported usage are available; stored Capability values are coarse user
ratings, not benchmark scores. Default, subtask and cleanup changes are proposed for approval, and referenced
connections need a working replacement before deactivation or deletion.

The history of a chat is compacted for the model only while a request would not fit, and
`context_compact` only covers the finished work of the current turn; `chat-context-compact` runs it
on request and points to `chat-compact` when the turn has nothing to compact. `chat-compact` is the
explicit way to start over with a small context: the old chat stays unchanged. Running it is the request,
so it does not ask for confirmation.

The `chat-schedule-*` skills never fill in a schedule value the user did not give: a missing date, time,
recurrence, success criterion, retry or cleanup rule is asked through `ask_user` (the date, time and recurrence
pickers for times), and a value already named in the chat or the branch is not asked again. A dismissed or
unanswered question schedules nothing. Creating or changing what a run does also makes the run able to
finish alone, because nobody is watching it: the skill works out which tools and directories the task
needs, reads the effective policies (chat overrides project overrides global), asks once to put the
needed tools at `Allow` in the chat scope with `app_security` `SetChatToolPolicy`, and asks for the
missing directories and access levels before adding their grants. A tool the user keeps at `Ask`, or a
`Deny`, is reported instead, because a run that reaches it is left `Blocked` waiting for a person. Time,
retry, cleanup and pause changes skip that check. Each has its own stopwatch icon. See
[Scheduled chats](35-scheduled-chats.md).

`chat-rename` has a dedicated executor because it changes the chat title under the chat mutation
lock. Automatic naming starts as soon as the first main-branch message is in the chat, beside the
turn rather than after its answer, and sends that message (and the answer, if one exists) in a
single request without `read_chat`. It runs on the connection marked for subtasks when there is
one, with reasoning lowered to `low` where the connection sends an effort at all. A chat still
unnamed after its first answer gets one more try. Explicit requests can rename
an existing chat, reading it through `read_chat`. `chat_id=current` resolves from the trusted tool-run context, and a UUID is
looked up only inside that project. Manual renames prevent a late automatic result from applying.

`chat-reply-suggest` is an executor so that it can run after every answer without a turn of its
own: one model call without tools gets the answer and the user message before it, and returns one
short message in the user's language, or `NONE`. It changes nothing; `IChatReplySuggestions` keeps
the draft per branch for the answer it was written for (`message_id`), and the Web reads it with
`GET /api/projects/{p}/chats/{c}/reply-suggestion?branchId=&leafMessageId=`, which waits for a draft
in progress, or `POST` to the same URL, which writes one now. Settings → Chat switches the automatic
drafts and the automatic chat names off (`PUT /api/settings/chat-automation`); the explicit
requests still work. See [Composer rules](15-composer-rules.md#suggested-reply).

`chat-comment-suggest` works the same way for a review comment being written: one model call
without tools gets the fragment, the message it is from or the file and diff around the lines, and
returns one short comment or `NONE`. It changes nothing and nothing keeps the draft;
`IReviewCommentSuggestions` runs it for `POST /api/projects/{p}/chats/{c}/reviews/comment-suggestion`
and skips an automatic request while Settings → Chat switches automatic comment drafts off. See
[Chat artifacts](24-chat-artifacts.md#suggested-comments).

## Tools

`mcp_app__skill_search` exposes matching enabled effective skill metadata to the main model. An
omitted query browses enabled skills up to the requested limit. A query is 1–5 English words; one
with letters outside the Latin script is refused with guidance to search in English, because the
metadata is English and such a query could only come back empty. Matches are ranked by
`SkillCandidateSelector` with the word matching `tool_search` shares (`SearchText`): an exact id
or alias first, then a whole word of the id, name or an alias, then a word the id begins with,
then a word of the description. Words are compared by their plain forms (`tests` finds `test`),
never inside another word, and common words such as `the` or `tool` are ignored. Every entry a
word reaches is a match, best first; `remaining` counts those beyond the limit. A family name
such as `mermaid` therefore lists the family. If a query has no matches, the result
has `matchedQuery=false`, no arbitrary fallback entries, and guidance to broaden the query or browse.
An exact-id query returns just that skill with its parameter and result schemas. An empty result
does not by itself mean the catalog is empty. `mcp_app__run_skill` validates arguments and runs a skill in
the current project. `app_read resource=Skills` lists the built-in, User and Project skills with
source, kind and revision, and returns the full SKILL.md when a query names the skill.
`app_skills` creates, updates, disables or deletes User and current Project skills with revision
checks and the ordinary tool-approval policy. `GET /api/skills` and the Skills drawer expose the
documents to the user. The last 50 run statuses and outputs are available through
`GET /api/skills/runs` and the drawer; this history is in memory until the Host restarts.

The user can invoke a skill from the composer: typing `/` lists the enabled skills, and the picked
one becomes a chip on the message (see [Composer rules](15-composer-rules.md#skills-from-the-slash-list)).
The message stores it as a `Skill` resource; submission rejects a skill that is missing or disabled
in the project, and the model's copy of the message starts with an instruction to run that skill.

## How the model picks skills

A model picks a skill best from the whole list in front of it, in whatever language the user
writes; a word search over English metadata finds nothing for a request in another language. So
the catalog is shown whole, in the most detailed form the budget allows, and search is the way
to look closer, not the way to find out what exists.

When the App tools are available and a skill can start, the standing `skills.catalog` layer
holds the rules (check before acting and when the user changes task, run a fitting skill before
other tools, never guess an id) and every enabled skill except the executors, which run on their
own. `SkillCatalogText` writes it in one of four forms, and `AdaptiveContextPolicy` keeps the most
detailed that fits the layer's share of the usable context, 10%.

A small context (below 16,384 usable tokens, such as the local model at 8,192) has no skills
unless the person invokes one with the message: the catalog layer is empty, `skill_search` and
`run_skill` are not offered, nothing is routed and no "active skill" reminder is given. Routing
alone is also off in any compact context (below 32,768 usable tokens). A playbook takes much
of a small window, and small models ran skills that did not fit the task, or tool names as skills,
again and again. An invoked skill keeps `run_skill` for that turn, and the message says which skill
to run. See [Tool selection](21-tool-selection-and-adaptive-compaction.md).

| Form | Each skill as | Built-in catalog, estimated |
|---|---|---|
| `Full` | `id: description` | about 12,500 tokens |
| `Brief` | `id:` and its one-line `summary`, or the first clause of the description | about 6,100 |
| `Ids` | its id | about 1,700 |
| `Families` | its family (the id up to its first hyphen) with a count; `skill_search` with the family name lists it | about 450 |

A form is never cut part way, because a model that sees some skills takes the rest for absent. In
every form the project's own skills come first, then the ones saved for the person, then the bundled
ones, with the catalog's order inside each source. A project skill also hides a User or built-in
skill with the same id, so what the model reads first is what would actually run. The ordering is a
stable sort by source alone: a layer parsed back from text no longer knows a line's source, and
the form chosen while the catalog is fitted to a budget must not reorder what the previous form
wrote.
When not even the families fit, only a two-sentence rule pointing to `skill_search` remains. The
estimates are the conservative estimator's; with the default 32,768-token window the catalog is
shown by family, with 49,152 by id, 65,536 in brief and from about 128,000 in full; 16,384 and
below list none. Full schemas are retrieved
only by exact-id search.

The layer is left out when no skill could start: `ChatAgent` resolves the policy of `run_skill`
once the run's tools are known, and omits the catalog when it is denied, or when it asks first in
a run nobody can answer, where the approval would be refused at once. A skill that asks first is
still offered in an interactive run; the person approves the call when it is made.
`skill_search` and `run_skill` compete for the schema budget like other task
capabilities; omitted ones can be discovered through `tool_search`.

A playbook's instructions stay in the conversation as the `mcp_app__run_skill` result. Before every model
step `ChatAgent` adds the run instruction `run.active-skill` naming the latest playbook loaded within
the last four user messages (`ISkillGuide.ActivePlaybookAsync`; a failed load does not count). It
tells the model to keep following that playbook while the user continues its task and to choose
again from the catalog when the task changes. A playbook can hand the work on by naming another
skill, as `code-tests-run` does with `code-bug-fix`.

`project-create` hands the work on instead of doing it: the chat that asked for the project belongs
to another project, so its file tools cannot reach the new directories. The playbook creates the
new project's first chat, submits the requested task there with `app_runs` and opens it with
`app_navigate`; the new chat's own turn is routed to `code-feature-implement` or another skill.

### Routing each turn

The catalog alone was not enough: a model read it and still did by hand what a playbook covers.
So before the first model step of every interactive turn that starts with a new user message,
`ChatAgent` asks `ISkillRouting`, which runs the `skill-route` executor: one model call without
tools, 12 seconds at most. The person waits on it before every turn, so it runs on the first
enabled connection marked for subtasks — usually a cheaper, faster model — and on the chat's own
connection when none is marked. It gets the message, the end of the
previous answer, the active playbook, the directories the project can already reach (root, tools and
recursion of each grant), the skill catalog and the permitted tools by their first
sentence, and returns up to two skill ids and eight tool names; unknown ones are dropped. The
tools, and those the chosen skills declare, receive pending discovery priority before the tool
selector cuts the list. Their admission still depends on the schema budget. The optional routing
request is checked by `IChatContextPlanner`. The router gets every skill the chat could be offered,
in the most detailed of the `Full`, `Brief` and `Ids` forms that fits its connection; it reads the
message in any language, which a word match before it could not. Only when not even the ids fit
does `SkillCandidateSelector` pick up to 12 candidates, the active playbook first, and when those
do not fit either, routing is skipped and discovery is left to the main chat instead of sending
an oversized model request. The form used is logged at debug level.

The directories are there because a message that only names a path ("study D:\repo and ...")
reads like a request for access: without them the router loaded `project-directory-add` for a
directory the project already covered, and that playbook stayed the active skill for the whole
turn. The router chooses it only when the message asks for access or names a directory no grant
covers with the access the task needs.

When the first skill is a playbook without required parameters, `ChatAgent` loads it itself: it
persists an `mcp_app__run_skill` call with `parameters: {}` and its result, as if the model had made
them, and plans the first step again with them in the context. Loading a playbook only returns
its instructions, so it needs no approval, and the transcript shows it as an ordinary skill call.
A hint alone was not enough: told to call `mcp_app__run_skill` first, a model still asked its own
questions and did the work by hand, and a playbook's last steps (such as `project-create` opening
the project's first chat) never ran. The run instruction `run.skill-route` (until the model's
first answer) then says to follow the loaded instructions from step 1, taking parameter values
from the message. For a skill with required parameters it says to call `mcp_app__run_skill` first,
before any question. A second skill is for the rest of the request. When the router returns only
the active playbook, the instruction says the message continues it.

A message whose skill the user picked in the `/` list, and a turn that resumes after an approval,
are not routed. Routing that fails, times out or finds nothing leaves the turn as it was.
"Pick a skill for each new message" in Settings → Chat (`ChatAutomation.RouteSkills`) turns routing off.
