# AI Client for Eclipse and 1C:EDT

The **AI Client** view embeds the regular AI.Web app served by the local Host. The **ACP Chat** view
uses the [Agent Client Protocol](https://agentclientprotocol.com) with AI Client or another agent.
The design is in
[IDE integration over ACP](../../docs/42-ide-integration-acp.md).

## Layout

| Module | What it is |
| --- | --- |
| `bundles/org.devteam.ai.acp` | The ACP client: JSON-RPC over the agent's standard streams, the agent process, permission requests. No Eclipse dependencies beyond Gson. |
| `bundles/org.devteam.ai.ui` | The embedded **AI Client** view, the **ACP Chat** view and its bundled page (`web/`), and their preferences. |
| `bundles/org.devteam.ai.workmate` | Finds an enabled Workmate MCP server and its connection settings. |
| `host-fragments/` | Self-contained Host fragments for Windows x64, Linux x64 and macOS Intel and Apple silicon. |
| `tests/org.devteam.ai.acp.tests` | JUnit 5 tests of the ACP client against a fake agent on pipes. |
| `tests/org.devteam.ai.ui.tests` | JUnit 5 tests of the view's controller against a fake agent on pipes. |
| `features/org.devteam.ai.feature` | The feature that installs the plugin bundles. |
| `sites/org.devteam.ai.site` | The p2 update site. |

## Building

Run from the solution directory with Maven 3.9 on PATH and JDK 17 or later installed. The target uses
a compatible `JAVA_HOME` when set, or looks for a JDK on PATH and in standard installation directories.
Set `JAVA_HOME` explicitly for a JDK in a custom location.

```powershell
dotnet run --project build -- build-eclipse-plugin
```

The build publishes all four Host runtimes, runs the Tycho tests against Eclipse 2023-12 and writes
one update site to `sites/org.devteam.ai.site/target/repository`, with a zip beside it. Eclipse p2
installs the Host fragment matching its OS and architecture. Direct Maven builds can run the Java
tests. The command above supplies the native payloads for installation.
The site includes the Eclipse Orbit Gson bundle and its licensing information in `about.html`.

## Installing

In Eclipse or EDT: **Help > Install New Software… > Add… > Local…**, pick the `repository` folder (or
**Archive…** and the zip), and install **AI Client**. Then click **AI** on the main toolbar.
In EDT, the button appears immediately after **Workmate** when that toolbar is available.
The **AI** view and **ACP Chat** carry the product's own icon, the mark the desktop window and the Web
app show.

The **AI** view starts the bundled Host on demand or connects to an already running compatible
Host. It reconnects automatically if the Host stops, reopening the selected chat and branch.
**ACP Chat** uses the bundled Host by default. **Preferences > AI Client** can specify a custom
ACP agent. The embedded view uses WebView2 on Windows and the platform's SWT browser engine elsewhere.

**Save data in workspace** under **Preferences > AI Client** is on by default.
The bundled Host keeps its data in `.metadata/.plugins/org.devteam.ai.ui/ai-client` under the
workspace. A new workspace store starts empty, with its own settings and model connections. When
the plugin starts a Host for that store, the operating system assigns an available loopback port.
When you save a change, Eclipse offers to open or reopen **AI** and connect to the Host for the
selected store. **ACP Chat** applies the change when it starts a new session. Turning the preference
off switches to the shared store. Re-enabling it reuses the workspace store.

Opening the embedded view selects one AI Client project for the entire workspace. Its chats appear
directly in the sidebar above **Other projects**. The workspace root receives one recursive Read/write grant.
Access to external project directories can be granted in AI Client's project settings. An enabled
Workmate MCP server is registered for the workspace project.
Drop files from Eclipse Project Explorer onto the message composer to attach them to the
current message.
For another agent, open **Window > Show View > Other… > AI Client > ACP Chat**. The editor context
commands open and add attachments to that view.

## Working on the ACP Chat page

The page is plain HTML, CSS and JavaScript with no build step. The `eclipse-chat-page` configuration in
`.claude/launch.json` serves `bundles/org.devteam.ai.ui/web` on port 52191; with stubs for the
`aiClient*` functions, `window.aiChat.receive(JSON.stringify(event))` draws any event the view sends.
