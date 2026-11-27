# ADR-016: IDE integration over the Agent Client Protocol

Status: Accepted. [IDE integration over ACP](../42-ide-integration-acp.md) is the plan and records which
increments are done.

Date: 2026-11-25

## Context

AI Client should be usable from inside Eclipse and 1C:EDT: a chat view next to the editor, the editor's
selection and files as context, and the IDE's own knowledge (1C metadata, markers, the project model)
available to the model as tools.

Three existing pieces shape the decision:

- **The Host** already has everything an outside client needs: projects with directory grants, chats,
  `submit` with resources, run snapshots over SSE (`/api/runs/events`), tool approvals
  (`/tools/decision`), `ask_user` answers (`/prompts/answer`), and stopping a run. It is an MCP client
  over stdio and Streamable HTTP. Models are reached through the OpenAI-compatible protocol
  (`IChatCompletionClient`, [ADR-014](ADR-014-replaceable-boundaries-and-user-scope.md) step 2).
- **The 1C "Workmate" (Напарник) plugins** for EDT and Eclipse embed a server-hosted web chat in JCEF
  and drive their own server's chat API. Their model loop lives on that server, and the web page asks
  the IDE to run tools. That contract is specific to their server and is not reused. The same plugins
  also ship an **MCP server** that exposes their IDE tools (`1C_Find`, `1C_GetObject`,
  `1C_EditMetadata`, markers, local history and others) over Streamable HTTP at
  `http://127.0.0.1:<port>/mcp` with a Bearer token. It is off by default and configured in the IDE's
  preferences.
- **The Agent Client Protocol (ACP)** is an open JSON-RPC protocol over stdio between an editor (the
  client) and a coding agent. The client starts the agent process and owns the UI: it renders the
  agent's `session/update` stream and answers `session/request_permission`. It passes its own MCP
  servers to the agent in `session/new`. Several editors and several agents already speak it.

## Decision

### AI Client exposes ACP and embeds AI.Web in the IDE

The **AI Client** view opens the regular AI.Web app served by the shared Host. The **ACP Chat** view
remains a general ACP client that can use AI Client or another ACP agent.

### The agent is a thin adapter in front of the shared Host

`AI.Host acp` is a new subcommand that speaks ACP on stdin and stdout. It does not run the engine. It
finds the Host that owns the data directory, starts the installed Host when none is running (as
`AI.Host open` does), and translates ACP into the Host's HTTP API and SSE run events.

Running the engine inside the adapter was rejected:

- the data directory admits one writer (`DataDirectoryLock`), so it would conflict with Desktop or the
  installed Host;
- chats started in the IDE would be invisible in Desktop and the Web app;
- it would be a second set of settings, connections and secrets.

The protocol code goes into a new project, `AI.Acp`, that depends on `AI.Contracts` only. `AI.Host`
references it and registers the subcommand.

### The embedded app uses the shared Host

The SWT browser loads the Host's own AI.Web URL. AI.Web reads and writes chats over its existing HTTP
API and receives updates over SSE. On opening the view, the plugin uses the AI Client ACP extension
`_ai-client/open_workspace` to prepare the workspace without creating a chat. The Host binds the
workspace path to one project and grants recursive read/write access to its root. The project URL
opens the normal chat list, shared with Desktop and
the browser. The ACP Chat view still renders ACP messages in its bundled page and provides the editor
context commands and the file and diff integration.

### IDE tools come from the Workmate MCP server

The plugin does not implement or copy IDE tools. When the Workmate plugin is installed and its MCP
server is enabled, the plugin passes that server's address and token when preparing the embedded
workspace or in `session/new.mcpServers` for an ACP chat. The Host connects to it like any other Streamable HTTP server, and its tool
policies and approvals apply. Without Workmate, the model has AI Client's own tools: files, search and
the sandboxed process runner.

### Models

Nothing in this decision is specific to a model provider. The Host uses whatever OpenAI-compatible
connections the user configured. The Workmate server's OpenAI-compatible endpoint
(`/openai_api/v1`) is one such connection, configured as usual and given no special support.

## Consequences

Positive:

- One source of truth for chats and one implementation of the full chat UI.
- Other ACP editors get AI Client for free. The Eclipse plugin works with other ACP agents.
- The agent can be built and tested in an existing ACP client before any Eclipse code exists.
- IDE tools are maintained once, by the Workmate plugin.

Negative and accepted:

- **ACP Chat renders the capabilities of the configured agent.** The full AI.Web view connects to
  AI Client Host.
- **The Host must be findable.** Desktop's embedded server listens on a random port. The process that
  holds the data directory lock has to publish its address (see the plan).
- **Workmate's MCP server is experimental and off by default.** Its tool set and behaviour are outside
  this project's control, so the plugin must cope with it being absent, disabled or incompatible.
- **Loopback access.** A request without an `Origin` header reaches the Host without a token. The
  adapter relies on that as every local program can today. Closing that gap is a separate security
  change, and the adapter then has to present a local token.
- **Two release trains.** The Eclipse plugin is a Maven and Tycho build with its own p2 update site, next
  to the .NET build.
