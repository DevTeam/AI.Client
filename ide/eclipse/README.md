# AI Client for Eclipse and 1C:EDT

An Eclipse plugin with a chat view that talks to an agent over the
[Agent Client Protocol](https://agentclientprotocol.com). By default the agent is AI Client
(`AI.Host acp`); any other ACP agent can be set in the preferences. The design is in
[IDE integration over ACP](../../docs/42-ide-integration-acp.md).

## Layout

| Module | What it is |
| --- | --- |
| `bundles/org.devteam.ai.acp` | The ACP client: JSON-RPC over the agent's standard streams, the agent process, permission requests. No Eclipse dependencies beyond Gson. |
| `bundles/org.devteam.ai.ui` | The **AI Client** view, its page (`web/`), and the **AI Client** preference page. |
| `tests/org.devteam.ai.acp.tests` | JUnit 5 tests of the ACP client against a fake agent on pipes. |
| `tests/org.devteam.ai.ui.tests` | JUnit 5 tests of the view's controller against a fake agent on pipes. |
| `features/org.devteam.ai.feature` | The feature that installs both bundles. |
| `sites/org.devteam.ai.site` | The p2 update site. |

## Building

JDK 17 or later and Maven 3.9:

```powershell
$env:JAVA_HOME = "C:\Program Files\Java\<jdk-17>"
mvn -f ide/eclipse/pom.xml verify
```

The build resolves Eclipse 2023-12 from `download.eclipse.org`, runs the tests, and writes the update
site to `sites/org.devteam.ai.site/target/repository` (and a zip beside it).

## Installing

In Eclipse or EDT: **Help > Install New Software… > Add… > Local…**, pick the `repository` folder (or
**Archive…** and the zip), and install **AI Client**. Then **Window > Show View > Other… > AI Client**.

**Window > Preferences > AI Client** sets the agent. The default is the installed AI Client Host
(`%LOCALAPPDATA%\Programs\AI Client Host\AI.Host.exe` with the argument `acp`). A chat works in the
project of the active editor, or the first open project, and AI Client gives that directory a project
of its own.

## Working on the chat page

The page is plain HTML, CSS and JavaScript with no build step. The `eclipse-chat-page` configuration in
`.claude/launch.json` serves `bundles/org.devteam.ai.ui/web` on port 52191; with stubs for the
`aiClient*` functions, `window.aiChat.receive(JSON.stringify(event))` draws any event the view sends.

## What this version does not do yet

The view is the skeleton of increment 4 of the plan, with the question cards, the settings row and the
file links of increment 5. It shows the answer as Markdown, tool calls with their results and links to
the files they touched, the plan, permission cards and `ask_user` forms, offers the session's approval
mode, model and reasoning level as selectors, opens a call's diff in the compare editor, and it can
stop a turn and start a new chat. Context commands (selection, files), JCEF in place of the SWT
browser, and the Workmate MCP server come with the next increments.
