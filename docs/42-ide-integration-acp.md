# IDE integration over ACP

Status: Implemented in the ACP agent and the Eclipse plugin. The decision is
[ADR-016](decisions/ADR-016-ide-integration-over-acp.md).

This document plans two deliverables:

- **the ACP agent**: `AI.Host acp`, an adapter between the Agent Client Protocol and the Host's HTTP API;
- **the Eclipse plugin**: the embedded AI.Web app and a general ACP chat for Eclipse and 1C:EDT.

```
Eclipse / EDT (AI.Web in SWT Browser) ──HTTP + SSE──► AI.Host
Eclipse / EDT (workspace setup and ACP Chat)
   │  ACP: JSON-RPC over stdio
   ▼
AI.Host acp (adapter) ──HTTP + SSE──► AI.Host (shared, owns the data directory) ──OpenAI-compatible──► models
                                          │
                                          └── MCP, Streamable HTTP ──► Workmate MCP server in the same IDE
                                                                       (http://127.0.0.1:7425/mcp, Bearer)
```

ACP method and field names below follow the published specification. Its version is pinned when work
starts, and methods the specification marks unstable (model selection, session listing, configuration
options) are used only behind the capability the other side advertises.

## Opening the workspace in AI.Web

The **AI** view starts its bundled `AI.Host acp --embedded-host` on demand and requests
`_ai-client/open_workspace` with the workspace root and an optional Workmate MCP server.
The adapter finds the shared Host and asks it to prepare the project. The
extension returns the project id and a local URL with `?project=…`. The view opens that URL in SWT
Browser (Edge/WebView2 on Windows) with `mainProjectId` set to the workspace project. AI.Web shows
the selected project's chats directly in the sidebar, with other projects folded into **Other
projects** by default. **Back to Workspace** returns to the main project from any other project.
The main project stays at the top level without changing the user's project pins. The Host rejects
deletion of projects linked to an IDE workspace. Chat history and future conversations use the same
project as in the desktop and browser clients.

While the **AI** view is open, it checks the Host's health. After two failed checks it opens the
workspace again over ACP, reusing a compatible Host or starting the bundled one for the same data
directory. If the address changes, the view opens the previously selected project, chat and branch
on the new address. Failed recovery attempts are retried while the view is open.

The Host saves the workspace binding alongside the project. An unambiguous existing project with a
grant for the workspace root is adopted with its chats. The Host creates one recursive Read/write
grant over the workspace root, which covers all subdirectories. When the workspace is reopened, the
Host removes any legacy IDE-generated grants for other directories and keeps manual grants. The
embedded page uses AI.Web's existing components and HTTP/SSE
interfaces. Use **ACP Chat** for another ACP agent or for the plugin's editor context commands.

## Part 1: the ACP agent

### Process and discovery

- `AI.Host acp` reads JSON-RPC messages from stdin, one per line, and writes them to stdout. Logs go to
  the Host's log directory and to stderr, never to stdout.
- **Finding the Host.** The adapter reads `host.json` (`HostProtocol.AddressFileName`) in the data
  directory through `IHostAddressFile.ReadAsync`. The file is a `PublishedHost`: the address and process
  of the server that holds `.lock`. `AiClientServer` writes it once the port is bound and removes it
  before it stops, so the installed Host and Desktop's embedded server on `127.0.0.1:0` are found the
  same way. The file outlives a crash, so the adapter checks the address with `/api/health` (product
  name and `HostProtocol.ApiVersion`) before it uses it. `/api/bridge/session` exists only in
  `--public-web` mode, so it does not serve this check.
- **A Host of another build is not reused.** `HostProtocol.ApiVersion` covers the contract, not the
  build: two builds of the plugin carry the same Host version, and a build that changes only the UI
  changes no assembly version at all. `/api/health` therefore also answers `BuildId`, from
  `HostBuildId.Of`: the stamps of the product's own `AI*.dll`, of `appsettings*.json` and of everything
  under `wwwroot`. `HostConnector` takes its own `BuildId` from the files beside the adapter — the
  same publish output — and answers a Host whose `BuildId` differs with `HostUnavailableException`
  instead of opening the previous build's UI in the workspace. It is a provenance mark rather than a
  security check, and it is read from stamps so that a start costs one directory walk. A Host older
  than this field answers no `BuildId` and is not reused either.
- **Starting the Host.** When no live Host is found, `HostConnector` (in `AI.Host`) starts one through
  `IHostProcess` and waits for it to publish its address. Concurrent ACP adapters for the same data
  directory serialize startup with `.host-startup.lock`. Each rechecks the address before starting
  a process, so two IDEs can share the one Host and still open their own workspace projects. With
  `--embedded-host` or a separate `--data-dir`, the adapter starts a web Host on
  `http://127.0.0.1:0`. Otherwise it uses the installed Host with `--public-web` and can also discover
  older installed Hosts at `HostProtocol.PublicHostAddress`. Initialization reports an incompatible
  API version explicitly and times out if no Host becomes ready.
- **The started Host does not hold the adapter's streams.** It outlives the adapter, and an editor
  waits for the adapter's stdout to close. On Windows it is started through ShellExecute, which
  inherits no handle; elsewhere its standard streams are pipes the adapter closes at once.
- **Lifetime.** The adapter is the IDE's child process and ends with it. Runs belong to the Host and
  keep going when the adapter exits. A reloaded session shows how they finished.
- **Stopping the workspace Host.** The Host outlives the workbench, so an upgraded plugin would find
  the previous build's Host and refuse it (above). The Eclipse plugin therefore offers, once per
  workbench run, to stop the Host of its own data directory — the state location's `ai-client`
  directory, which only `Save data in workspace` uses. `Activator` asks in
  `IWorkbenchListener.preShutdown`, while the display is still alive, and `POST /api/host/stop` is a
  graceful stop: runs in progress are recorded as interrupted by a shutdown, the address file is
  withdrawn and the data directory is released, as the tray icon's Quit does. Declining or dismissing
  the question leaves the Host running; the shared Host of the desktop app and of the browser client
  is never asked.

### Lifecycle mapping

| ACP | Host |
| --- | --- |
| `initialize` | Version check. Agent capabilities: prompt capabilities `image` and `embeddedContext`, MCP capabilities `http` (implemented); `loadSession` with `session/load`. |
| `session/new {cwd, mcpServers}` | Find or create the project whose directory grant is `cwd` (canonical path, recursive). Register `mcpServers` (below). Create a chat with `CreateChatRequest`. The session id is the chat id. |
| `session/load {sessionId, cwd, mcpServers}` | Implemented. The chat is looked for in the project of `cwd`, so a chat of another workspace answers `-32002`. Its transcript is replayed (`HistoryReplay`): the person's messages as `user_message_chunk`, answers as `agent_message_chunk`, tool calls with results and diffs as in a live turn; then the answer carries `modes` and `configOptions`. |
| `session/prompt {prompt[]}` | `POST .../submit` with `Mode = Send`. Answer when the run of that chat leaves the running states. |
| `session/cancel` | `POST .../stop`. The pending `session/prompt` answers with `stopReason: cancelled`. |
| `session/set_mode`, `session/set_config_option` | Implemented (`SessionOptions`). The chat's `ToolApprovalMode` as modes `ask`, `auto`, `full-access`, and as the `mode` configuration option (category `mode`, type `select`) for clients that use configuration options, which supersede modes; `session/new` and `session/load` answer with both. |
| model selection | Implemented as configuration options: `model` (category `model`) lists `default` and the user's enabled connections by id, and sets the chat's connection; `reasoning` (category `thought_level`) lists `default` and the reasoning efforts, and sets the chat's. ACP has no model method of its own; a client without configuration options keeps the defaults. |

**Content blocks → resources.** Implemented (`PromptContentBuilder`); `initialize` advertises `image`
and `embeddedContext`.

- `text` blocks, joined by blank lines, are the message text.
- A `resource_link` or embedded `resource` whose `file:` URI names a file or directory on this computer
  is registered in the project's resource catalog (`POST /api/projects/{id}/resources`, which refuses a
  path outside the project's read grants) and attached as that entry. A line range in the URI fragment
  (`#L12`, `#L12-40`, `#L12-L40`) becomes `Lines`, and the Host reads those lines when the message is
  sent; a file without a range is sent with `IncludeContent`, and the Host keeps the whole file as it
  is then. The text an embedded resource carries is not used: the model sees the file as its tools will
  find it. Unsaved editor changes therefore do not reach the model; the plugin saves first, or a later
  `fs/*` route reads the buffers.
- Any other embedded resource (an untitled buffer, a URI that is not a local file) and any blob is
  uploaded to the project (`POST /api/projects/{id}/assets`) under a name with an extension, which the
  Host takes the kind from; an `image` is uploaded the same way.
- `audio` and links to anything but local files are refused with `-32602`.

**MCP servers from the client.** Implemented (`ClientMcpServers`). ACP passes these servers to the
session; the Host keeps MCP servers per user and, by default, offers each one in every project. So each
entry is upserted as a user-level server with `ProjectOnly` set: such a server is offered only in
projects whose security settings bind it and switch it on, and the session's project is bound to it.
Other projects, and Desktop chats in them, do not get the editor's tools.

- `initialize` advertises `mcpCapabilities.http`; stdio is taken as every agent must, SSE is refused.
- The server id is derived from the entry's name and URL (or command and arguments), so the same server
  passed again, in this session or a later one, is the same entry and keeps its cached tool list, its
  tool policies and what the person changed (enabled, server policy, name). A project that switched
  the server off keeps it off.
- The name is `<name> (<host:port>)` or `<name> (<executable>)`, with part of the id appended if another
  server already has it.
- `Authorization: Bearer <token>` becomes the server's credential, saved on every `session/new` so a
  token the editor renewed reaches the Host; other headers are not sent, and stderr says so. A stdio
  server's environment is saved as secrets.
- Entries are not removed when the session ends: the editor passes them again, and runs of the session
  may outlive the adapter.
- The model reaches these tools like any other: offered directly when the tool selection picks them,
  otherwise through `tool_search` and `call_tool`.

### Run stream → `session/update`

Each `session/prompt` subscribes to `/api/runs/events` before it submits, so it misses nothing the
turn does, and also polls `/api/runs` every second in case the stream coalesced a frame away or broke.
Frames older than the submitted run's revision describe the previous turn and are ignored. The turn is
over when the run stopped (`Failed`, `Interrupted`, `Paused`) or nothing generates and the message has
left the queue; a `Completed` run that still holds the message is the previous turn's state.

| Run state | ACP update |
| --- | --- |
| `DraftContent` and `StreamingContent` grow | `agent_message_chunk` with the new suffix. When a draft turns out to be a preamble to a tool call, nothing is retracted; the text stays as said. |
| reasoning | `agent_thought_chunk`. Not sent: the Host's contracts carry no model reasoning to send. |
| `DraftToolCall`, then an entry in `ActiveTools` | `tool_call` with `status: pending`, then `in_progress`, a title, a `kind` (`read`, `edit`, `search`, `execute`, `fetch`, `other`) and the file locations it touches |
| tool result in `MessageDelta` | `tool_call_update` with `completed` or `failed` and its content: the result's summary and body as the Host's own UI presents them. |
| the run's `WorkspaceChanges` | another `tool_call_update` of the finished call that named the changed file, carrying its result again plus the file's unified diff as a fenced `diff` block. The Host measures changes per turn, not per call, so the call is matched by path; ACP's `diff` content (old and new text) would need the whole files and is left for later. |
| the chat's plan ([Chat plans](37-chat-plans.md)) | `plan`, implemented: the plan a plan tool result sets, its steps as entries (`medium` priority; skipped and failed steps count as `completed`, which ACP's statuses leave no other place for). |
| skills ([Skills](27-skills.md)) | `available_commands_update`, implemented: each enabled skill under its id and aliases, sent right after the `session/new` or `session/load` response (`JsonRpcReply.After`). A prompt whose text starts with `/command` attaches that skill and sends the rest as the text. |
| `PendingApproval` | `session/request_permission` (below) |
| `PendingPrompt` | `ask_user` (below) |
| `Completed`, `Failed`, `Interrupted` | the answer to `session/prompt`: `end_turn`; a failure becomes a JSON-RPC error with the run's message. A step limit becomes `max_turn_requests`. |

Snapshots are coalesced, so a chunk may carry several tokens, and a short model step may finish
between two snapshots without ever being seen as a draft. `TurnText` therefore streams each draft's
growth as it comes and, when the turn ends, reconciles it with the assistant messages the turn stored:
a message that continues a streamed step sends only the rest under the same message id, one nothing
was streamed for is sent whole, and a draft that was never stored (prose dropped before a tool call)
matches nothing. If the latency proves too coarse, the Host gets a text-delta event for subscribers
that ask for one. That decision waits for a measurement.

Implemented in increment 2: text drafts and stored answers (`agent_message_chunk`), the end of the turn
and its stop reason. Increment 3 added tool calls (`TurnTools`, described by `ToolCallDescriber`
through the Host's `IToolPresentations`), their results and file diffs, approvals and questions. Plan,
commands, reasoning and the rest of the table are still to come.

### Approvals and questions

- **`PendingApproval` → `session/request_permission`.** The tool call is described as in the stream.
  Options:

  | ACP option | `ToolApprovalAction` |
  | --- | --- |
  | `allow_once` | `Allow` |
  | `allow_always` | `AllowForChat`. For `process_run`, one extra `allow_always` option per `CommandApproval.Options` entry, sent with that `Pattern`. |
  | `reject_once` | `Deny` |

  A cancelled request (`outcome: cancelled`) is a `Deny`. The approval's own timeout still applies on
  the Host. A command approval's warnings go into the request's content, and its title shows the
  command. A request runs beside the turn; when the turn ends first, it is abandoned, and an answer
  that comes too late gets `Conflict` from the Host and is dropped.
- **`PendingPrompt` (`ask_user`).** Implemented. A client that advertises
  `clientCapabilities.elicitation.form` gets the prompt as a form elicitation (`elicitation/create`,
  mode `form`, `UserPromptForms`). A form schema is a flat object of primitive properties, so each
  question is one property named by its position (`q1`, `q2`, …): options as a string `enum`, several
  choices as an array of them, a typed alternative to the options as `qN_other`, a number or scale as a
  number with its bounds, a range as `qN_from` and `qN_to`, a colour or picker as a string value, and
  text and paths as a string (directories one per line). An accepted form is the answer; a declined or
  cancelled one dismisses the prompt. A client without form elicitation gets a single-choice question
  with plain options as `session/request_permission` whose options are the answers, plus "Skip the
  question" (`reject_once`), which answers `Dismissed`; anything richer waits for the AI Client window,
  or expires on the Host as a person who walked away would ([Asking the user](19-ask-user.md)). The
  `_aiclient/ask_user` extension is not needed: a client that wants every question advertises
  elicitation.

### Not in the first version

- `fs/read_text_file` and `fs/write_text_file`. Tools read and write the disk through the sandbox, and
  the plugin refreshes the files named in `tool_call_update` locations. Routing reads through the
  editor's unsaved buffers needs a channel from the Host back to the adapter. It is planned separately
  if unsaved buffers turn out to matter.
- ACP terminals. Processes run in [the sandbox](38-process-sandbox.md).
- Queueing, asides, forks and branches. ACP sends prompts one at a time. A branch other than the chat's
  current one is reachable from "Open in AI Client".

### Tests

- Mapping tests in `AI.Acp` without a Host: content blocks to resources, snapshots to updates (suffix
  diffing, tool call life cycle, stop reasons), approvals to options and back.
- An end-to-end test that starts a scratch Host with [the fake LLM](13-headless-chat-testing.md),
  drives `AI.Host acp` over pipes, and checks `initialize`, `session/new`, a prompt with a tool call and
  an approval, `session/cancel`, and `session/load`.
- A manual check in an existing ACP client (Zed or a JetBrains IDE) before the Eclipse plugin exists.

## Part 2: the Eclipse plugin

### Repository and build

- `ide/eclipse/` in this repository, a Maven and Tycho build of its own, Java 17. It is not part of the
  .NET solution or `build test-all`. CI runs it as a separate `eclipse-plugin` job, which builds the
  bundles, runs the test fragments and keeps the update-site zip as an artifact.
- The plugin builds against the public Eclipse 2023-12 repository and uses standard Eclipse APIs in
  both Eclipse and EDT.
- Provisional bundle ids under `org.devteam.ai` (the product's domain is `dev-team.org`):

| Bundle | Purpose | Depends on |
| --- | --- | --- |
| `org.devteam.ai.acp` | ACP types, JSON-RPC over stdio, starting and supervising the agent process. No UI. | Gson |
| `org.devteam.ai.ui` | Embedded AI.Web, ACP Chat, editor context, diff preview, preferences | Eclipse platform, SWT Browser, JFace text, compare |
| `org.devteam.ai.workmate` | Finds the Workmate MCP server when Workmate is installed | Equinox preferences and secure storage |

- The `org.devteam.ai.feature` feature packages the three plugin bundles, Gson and one filtered
  fragment per supported Host runtime in a single p2 update site. p2 selects the fragment that matches
  the workbench platform.
- ACP types are generated from the specification's JSON schema and committed. LSP4J's JSON-RPC is not
  used: it frames messages with `Content-Length` headers, and ACP sends one message per line.

### Starting the agent

- The default agent is the bundled Host. In **ACP Chat**, an executable in **Preferences > AI Client**
  selects a custom ACP agent.
- One agent process per workbench, started on first use and restarted on failure with backoff. Its
  stderr goes to the Eclipse error log at debug level.

### Sessions and context

- **ACP working directory.** With the configured AI Client Host, `cwd` is the workspace root so
  chats can use the workspace project. With other agents it is the active Eclipse project's location,
  falling back to the first open project or the workspace root.
- **Context the user adds:** the selection (`resource` with the selected text and a `file:` URI with a
  line range), the current file (`resource_link`), files from the Project Explorer, and images pasted
  into the input. A selection is sent as its text rather than as a file the agent reads later, because
  the editor may hold unsaved changes and the person is looking at those lines. A file or a directory is
  sent as a `resource_link`, so the agent reads it itself and sees the disk as it is; a directory is one
  item, not one item per file inside it. What was added shows as chips above the composer, each one can
  be taken back before the message is sent, and a message may consist of context alone.
- **Commands:** "Add Selection to ACP Chat" and "Add File to ACP Chat" on the editor's context menu and
  under the AI Client menu of the menu bar, and "Add to ACP Chat" for a selection in the Project
  Explorer. A command brings the view forward and fills its context row; nothing is sent, because the
  person is about to write the message. A command run with nothing selected adds nothing.
- **Open in AI Client** opens the chat in AI Client's own window, in the IDE's internal browser, at the
  project and chat: `session/new` and `session/load` answer with two fields beyond the protocol's, the
  project's id and the Host's address, and the view composes `<host>?project=&chat=` from them for the
  Web app, whose deep link restores exactly that chat. The action is hidden until a session exists and
  for an agent that does not send them, rather than opening a page that is not the chat.

### Chat view

- A page shipped in `org.devteam.ai.ui`, made of plain HTML, CSS and JavaScript with no build step. It
  renders Markdown, tool calls with their status and diffs, plans, and permission and question cards.
- **Markdown:** a streaming answer is kept as its source and drawn again as a block at a time —
  headings, paragraphs, fenced code, lists, quotes, rules and tables, with inline code, bold, italic and
  links.
  It is built from DOM nodes and never from markup, so an answer cannot become an element: model HTML
  shows as text, and a link shows its target in a tooltip instead of being followed, because the page
  never reaches the network. The drawing waits for a moment of quiet, so an answer arriving in pieces
  is not parsed again for every piece, and the last piece is drawn at `turnEnd`.
- Java and the page exchange JSON messages through the browser bridge. The page never talks to the
  network.
- The page takes the design tokens of [Styles and palette](33-styles-and-palette.md) (copied as one
  block, light and dark) and follows the Eclipse theme. The theme is read from the colour the view stands
  on rather than from the theme's id, so a theme this plugin never heard of — another product's, a
  high-contrast one, a user's own CSS — is followed too; a restyle of the widget is what tells the page
  the theme changed, and the same theme is never sent twice. The theme travels with the page's address on
  the first load, so a dark workbench never shows the page light for a moment. Opened on its own in a
  browser, the page takes the operating system's preference instead.
- **Diffs:** after an edit tool completes, the plugin refreshes the affected resources so editors and
  builders see the change. The `diff` a tool call carries becomes a **Compare** link that opens the
  compare editor with the file before the change on the left and after it on the right; the diff is
  read from its text (`UnifiedDiff`), and a diff the agent cut short says so in the title. Nothing in
  the comparison can be edited or saved: it is a view of the change, not a second copy of the file.
- **Locations:** a tool call's file locations are links that open the file at the line in an editor,
  through the workspace for a file of the workspace and through the local file system for one outside
  it. A path that no longer exists is ignored: the agent probably removed it.

### Workmate MCP server

The `org.devteam.ai.workmate` bundle reads the Workmate plugin's settings without depending on its
bundles, so the chat installs and runs on a workbench that has no 1C:EDT:

- instance preferences of node `com.e1c.edt.ai.mcp.ui`: `mcpServerEnabled` and `mcpServerPort`
  (default 7425);
- the token from secure storage node `/com/e1c/edt/ai/mcp`, key `token`;
- whether the plugin is installed at all, from the presence of its bundle, so the view can tell "off"
  from "not there".

When the server is usable, the plugin adds it to `session/new.mcpServers` as an HTTP server named `edt`
at `http://127.0.0.1:<port>/mcp` with `Authorization: Bearer <token>` — the only header the agent's
client MCP support keeps. The address is loopback because the token is the only thing guarding the
server. When Workmate is installed but its server is off, or has no token, nothing is passed and the
view says why above the composer, with an action that opens Workmate's own preference page; that page
is found through its contribution rather than by a hard-coded id. A workbench without Workmate says
nothing at all, because it is not missing anything.

Every read is defensive — a missing node, a value of the wrong type, a port outside 1..65535, a locked
secure store — and each of those means "no server", never a failed session. The rules that decide this
are apart from the Eclipse stores (`WorkmateServer.Settings` and `Tokens`), so 11 tests cover every
combination without a workbench.

Approvals stay with AI Client: the Workmate server's own confirmation mode should be off for this use,
and it is off by default (`NONE`).

### Not in the first version

- Inline completion (ghost text). ACP does not cover it.
- Commands specific to 1C:EDT beyond what the Workmate tools give the model.
- Unsaved buffers through `fs/*` (see Part 1).

## Trying the agent

Any ACP client can start it. In Zed, for example, add to `settings.json`:

```json
"agent_servers": {
  "AI Client": {
    "command": "C:\\Users\\<user>\\AppData\\Local\\Programs\\AI Client Host\\AI.Host.exe",
    "args": ["acp"]
  }
}
```

`--data-dir <path>` after `acp` points it at another data directory; a Host is started for it when
none runs. The model is the user's default connection, as for any new chat.

## Increments

Each increment ends in something that can be tried.

1. **Discovery file.** Done: the process holding `.lock` publishes its address in `host.json`. Desktop
   and the installed Host both do it through `AiClientServer`. Covered by `HostAddressFileTests` and
   `ServerStartupTests.PublishesTheBoundAddressWhileRunning`.
2. **Agent, text only.** Done. `AI.Acp`, `AI.Host acp`: `initialize`, `session/new` (project, grants, chat),
   `session/prompt` with text and file links, `agent_message_chunk`, `session/cancel`.
   `AcpEndToEndTests` drive a Host in the test process with a scripted model; the real `AI.Host acp`
   was driven over stdio against a scratch data directory, starting its Host and reusing it. Not yet
   tried in Zed or a JetBrains IDE.
3. **Agent, complete.** Done. Each part has end-to-end tests in `AcpEndToEndTests`:
   - tool calls with results and diffs, and permissions (the scripted model writes a file through
     `write_file`, with the client allowing and denying it);
   - the client's MCP servers, limited to the session's project (the built-in server's executable
     stands in for the editor's stdio server; its tool is reached through `tool_search` and
     `call_tool`, and another project finds nothing of it);
   - attachments (a selected line range and an image reach the stored message);
   - `session/load` (a session loaded in a new connection replays its conversation and takes prompts);
   - the approval mode, the model and the reasoning level as modes and configuration options;
   - the plan and skills as commands (a bundled playbook runs through its command);
   - `ask_user` through form elicitation, with the single-choice permission request as the fallback.

   Not sent: `agent_thought_chunk`, for want of model reasoning in the Host's contracts.
4. **Plugin skeleton.** Done. `ide/eclipse/` holds the Tycho build: `org.devteam.ai.acp` (JSON-RPC
   over the agent's streams, the agent process, permission requests), `org.devteam.ai.ui` (the chat
   view, its page, the preference page), `org.devteam.ai.acp.tests` (JUnit 5 against a fake agent on
   pipes), `org.devteam.ai.ui.tests` (JUnit 5 against a fake agent on pipes, driving the controller),
   the feature and the p2 site. `mvn -f ide/eclipse/pom.xml verify` builds all seven modules and
   writes the update site; the tests pass. The ACP view shows text and tool calls and accepts prompts,
   and every failure — a missing executable, a refused handshake, a failed turn, an agent that goes
   away — is a card with its reason, what to do next, the folded details and a retry. Not installed
   into a real Eclipse or EDT during this increment.
5. **ACP Chat.** The ACP client
   announces `elicitation.form` and routes it, so an `ask_user` question arrives as a card with one
   control per property of the agent's flat schema (a select, checkboxes, number boxes, a range's two
   ends, a free-text box, an area for paths), an **Answer** that sends the agent's own keys and a
   **Let the agent decide** that declines. The session's settings are selectors above the composer,
   drawn from the `session/new` answer: the approval mode (sent as `session/set_mode`), the model and
   the reasoning level (sent as `session/set_config_option`, whose answer says what the settings are
   now), and a refused setting is a card rather than a silent no-op. An answer is Markdown, drawn from
   DOM nodes rather than markup and never followed out of the page. A tool call shows the files it
   touched as links that open them at their line, and each diff it carries as a **Compare** link into
   the compare editor. The view follows the Eclipse theme, read from the colour under the view rather
   than from a theme id. Commands add the editor's selection, the editor's file and the Project
   Explorer's files to the next message, which shows them as chips and sends them as `resource` and
   `resource_link` blocks (a test checks the exact URIs, including a Windows path and a line range).
   **Open in AI Client** opens the chat in AI Client's own window through the two extra fields of the
   `session/new` answer. `mvn -f ide/eclipse/pom.xml verify` runs 43 tests; `dotnet run --project build
   -- test-all` covers the agent's side, including the extra session fields.
6. **Workmate tools.** Done in the plugin, not tried against a real Workmate installation. The
   `org.devteam.ai.workmate` bundle reads the server's settings by node and key — enabled flag, port,
   token from secure storage — and the view passes it as an HTTP entry of `session/new.mcpServers` with
   a bearer token. A server that is off, unconfigured or absent adds no entry, and the view says why
   above the composer with an action into Workmate's own preference page. The agent side already took
   an HTTP server named `edt`: `AcpEndToEndTests` drives one through `tool_search` and `call_tool`, and
   limits it to the session's project. 11 tests of the bundle cover the combinations of state; 2 more
   of the view show the list on the wire. Discovery of the *tools* themselves is the Host's: the first
   session that gets the server lists them, which the Workmate installation itself is needed for.
7. **Release.** Done as the p2 update site and its installation notes: `verify` writes
   `sites/org.devteam.ai.site/target/repository` and a zip of it, and
   [Public web and installers](26-public-web-and-installers.md) describes the Eclipse and
   1C:EDT route — the zip through **Install New Software → Add → Archive**, **Show View → Other… →
   AI Client → AI**, the preferences for the Host and ACP agent, and the Host installer. The update site
   was installed in Eclipse 2023-12 and 1C:EDT 2026.1 on Windows.

## Open questions

- Whether coalesced snapshots stream text smoothly enough, or the Host needs a text-delta event
  (to be measured with a real model in an ACP client).
- The final bundle ids and the plugin's name in the Eclipse Marketplace.
