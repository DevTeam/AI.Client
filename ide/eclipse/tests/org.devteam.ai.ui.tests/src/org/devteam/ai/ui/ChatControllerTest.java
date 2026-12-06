package org.devteam.ai.ui;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.File;
import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;

import org.devteam.ai.acp.AcpClient;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

import com.google.gson.JsonObject;

/**
 * The error paths of the chat view: what the page is told when the agent cannot start, refuses the
 * handshake, fails a turn, or goes away in the middle of one. Every case must end in an error card
 * that carries a reason, a hint, the details and a usable retry, and must leave the chat usable.
 */
class ChatControllerTest {

    private final Recorder page = new Recorder();
    private FakeAgent agent;
    private ChatController controller;
    private int starts;

    /** Applied to every agent the chat starts, so a retried or a restarted agent behaves the same way. */
    private volatile String handshakeError;
    private volatile String initializeResult;
    private volatile String turnError;
    private volatile boolean hangUpOnTurn;
    private volatile boolean holdTurn;
    private volatile Runnable beforeTurn;
    /** The {@code session/new} result every agent the chat starts answers with. */
    private volatile String sessionResult = "{\"sessionId\":\"s1\"}";
    /** What {@code session/set_config_option} answers with, the configuration after the change. */
    private volatile String configResult = "{\"configOptions\":[]}";
    /** An error message for both setting requests, or null. */
    private volatile String settingsError;

    @AfterEach
    void dispose() {
        if (controller != null) controller.dispose();
        if (agent != null) agent.close();
    }

    @Test
    void reportsAnAgentThatCannotBeStartedWithTheCommandAndTheReason() {
        controller = new ChatController(page, () -> List.of("C:\\missing\\AI.Host.exe", "acp"),
                (command, directory, listener, log) -> {
                    starts++;
                    throw new IOException("Cannot run program \"C:\\missing\\AI.Host.exe\": error=2, "
                            + "The system cannot find the file specified");
                });

        controller.send("Hello", directory());

        var error = page.await("error");
        assertEquals("start", error.get("kind").getAsString());
        assertEquals("The agent could not be started", error.get("title").getAsString());
        assertTrue(error.get("text").getAsString().contains("The system cannot find the file specified"), error.toString());
        assertTrue(error.get("hint").getAsString().contains("Preferences"), error.toString());
        assertTrue(error.get("retry").getAsBoolean());
        var details = new java.util.ArrayList<String>();
        error.getAsJsonArray("details").forEach(line -> details.add(line.getAsString()));
        assertEquals("Command: C:\\missing\\AI.Host.exe acp", details.get(0), details.toString());
        assertTrue(details.get(1).startsWith("IOException: "), details.toString());
        page.awaitBusy(false);

        controller.retry();
        page.await("error");
        assertEquals(2, starts, "a retry must start the agent again");
    }

    @Test
    void switchesBundledHostStorageOnlyForANewChat() {
        var workspaceData = new AtomicBoolean();
        var shared = List.of("AI.Host.exe", "acp", "--embedded-host");
        var isolated = List.of("AI.Host.exe", "acp", "--embedded-host", "--data-dir", "workspace data");
        var commands = new ArrayList<List<String>>();
        controller = new ChatController(page, List::of, (command, directory, listener, log) -> {
            commands.add(command);
            return connect(listener, log);
        }, workspaceData::get, selected -> selected ? isolated : shared);

        controller.send("Start in shared storage", directory());
        page.awaitBusy(false);
        workspaceData.set(true);
        controller.send("Keep the current chat", directory());
        page.awaitBusy(false);
        assertEquals(List.of(shared), commands);

        controller.newChat();
        controller.send("Start in workspace storage", directory());
        page.awaitBusy(false);
        controller.newChat();
        controller.send("Reuse the workspace Host", directory());
        page.awaitBusy(false);
        assertEquals(List.of(shared, isolated), commands);

        workspaceData.set(false);
        controller.newChat();
        controller.send("Return to shared storage", directory());
        page.awaitBusy(false);
        assertEquals(List.of(shared, isolated, shared), commands);
    }

    @Test
    void keepsTheAgentsLastOutputForTheDetails() {
        controller = new ChatController(page, () -> List.of("AI.Host.exe", "acp"), (command, directory, listener, log) -> {
            starts++;
            log.accept("ACP: starting the host");
            log.accept("Unhandled exception: the model key is missing");
            return connect(listener, log);
        });
        turnError = "The turn failed.";

        controller.send("Hello", directory());

        var error = page.await("error");
        var details = new java.util.ArrayList<String>();
        error.getAsJsonArray("details").forEach(line -> details.add(line.getAsString()));
        assertTrue(details.stream().anyMatch(line -> line.contains("the model key is missing")), details.toString());
        assertTrue(details.stream().anyMatch(line -> line.startsWith("JSON-RPC error ")), details.toString());
    }

    @Test
    void reportsARefusedHandshakeAsAChatThatCouldNotStart() {
        controller = controllerStartingAnAgent();
        handshakeError = "Protocol version 9 is not supported.";

        controller.send("Hello", directory());

        var error = page.await("error");
        assertEquals("session", error.get("kind").getAsString());
        assertEquals("The chat could not be started", error.get("title").getAsString());
        assertTrue(error.get("text").getAsString().contains("Protocol version 9"), error.toString());
        assertTrue(error.get("retry").getAsBoolean());
        assertTrue(error.getAsJsonArray("details").toString().contains("-32603"), error.toString());
        page.awaitBusy(false);

        // A connection whose handshake failed is dropped: the next message starts a new agent.
        controller.send("Again", directory());
        page.await("error");
        assertEquals(2, starts, "a broken handshake must not be reused");
    }

    @Test
    void reportsATurnTheAgentFailedAsTheTurnError() {
        controller = controllerStartingAnAgent();
        turnError = "The model connection is not configured.";

        controller.send("Hello", directory());

        var error = page.await("error");
        assertEquals("turn", error.get("kind").getAsString());
        assertEquals("The turn failed", error.get("title").getAsString());
        assertEquals("The model connection is not configured.", error.get("text").getAsString());
        assertTrue(error.get("hint").getAsString().contains("AI Client"), error.toString());
        assertTrue(error.get("retry").getAsBoolean());
        page.awaitBusy(false);
    }

    @Test
    void keepsWhatWasStreamedAndReportsAnAgentThatGoesAway() {
        controller = controllerStartingAnAgent();
        hangUpOnTurn = true;
        beforeTurn = () -> send(update("Half an answer"));

        controller.send("Hello", directory());

        var update = page.await("update").getAsJsonObject("update");
        assertEquals("Half an answer", update.getAsJsonObject("content").get("text").getAsString());

        var error = page.await("error");
        assertEquals("connection", error.get("kind").getAsString());
        assertEquals("The agent stopped", error.get("title").getAsString());
        assertTrue(error.get("text").getAsString().contains("closed the connection"), error.toString());
        assertTrue(error.get("retry").getAsBoolean());
        page.awaitBusy(false);
    }

    @Test
    void retrySendsTheSameMessageAgainAndThePageDropsTheOldCards() {
        controller = controllerStartingAnAgent();
        turnError = "The model is busy.";

        controller.send("Explain this method", directory());
        assertTrue(page.await("error").get("retry").getAsBoolean());

        agent.promptError = null;
        controller.retry();

        assertEquals("retry", page.await("retry").get("type").getAsString());
        assertEquals("Explain this method", page.await("user").get("text").getAsString());
        assertEquals("end_turn", page.await("turnEnd").get("stopReason").getAsString());
        assertEquals(List.of("Explain this method", "Explain this method"), agent.prompts());
    }

    @Test
    void aCancelledTurnEndsAsCancelledAndNotAsAnError() throws Exception {
        controller = controllerStartingAnAgent();
        holdTurn = true;

        controller.send("Hello", directory());
        page.awaitBusy(true);
        controller.cancel();

        assertEquals("s1", agent.awaitCancel(), "the client sends session/cancel for the session");
        assertEquals("cancelled", page.await("turnEnd").get("stopReason").getAsString());
    }

    @Test
    void stoppingAnswersAnOutstandingPermissionAsCancelled() throws Exception {
        controller = controllerStartingAnAgent();
        holdTurn = true;
        beforeTurn = () -> send("{\"jsonrpc\":\"2.0\",\"id\":99,\"method\":\"session/request_permission\","
                + "\"params\":{\"sessionId\":\"s1\",\"toolCall\":{\"toolCallId\":\"c1\",\"title\":\"Write a file\"},"
                + "\"options\":[{\"optionId\":\"allow\",\"name\":\"Allow\",\"kind\":\"allow_once\"}]}}");

        controller.send("Hello", directory());
        page.await("permission");
        controller.cancel();

        assertEquals("s1", agent.awaitCancel());
        var outcome = agent.awaitResponse().getAsJsonObject("result").getAsJsonObject("outcome");
        assertEquals("cancelled", outcome.get("outcome").getAsString());
        assertEquals("cancelled", page.await("turnEnd").get("stopReason").getAsString());
    }

    @Test
    void aDismissedPermissionDoesNotFailTheTurn() {
        controller = controllerStartingAnAgent();
        beforeTurn = () -> send("{\"jsonrpc\":\"2.0\",\"id\":99,\"method\":\"session/request_permission\","
                + "\"params\":{\"sessionId\":\"s1\",\"toolCall\":{\"toolCallId\":\"c1\",\"title\":\"Write a file\"},"
                + "\"options\":[{\"optionId\":\"allow\",\"name\":\"Allow\",\"kind\":\"allow_once\"}]}}");

        controller.send("Hello", directory());
        var permission = page.await("permission");
        controller.answerPermission(permission.get("id").getAsString(), null);

        assertEquals("end_turn", page.await("turnEnd").get("stopReason").getAsString());
    }

    @Test
    void showsAQuestionAndSendsTheAnswerBack() throws Exception {
        controller = controllerStartingAnAgent();
        beforeTurn = () -> ask("{\"sessionId\":\"s1\",\"mode\":\"form\",\"message\":\"Which colour?\","
                + "\"requestedSchema\":{\"type\":\"object\",\"properties\":{"
                + "\"q1\":{\"type\":\"string\",\"title\":\"Colour\",\"enum\":[\"Blue\",\"Red\"]}}}}");
        holdTurn = true;

        controller.send("Hello", directory());
        var question = page.await("question");
        assertEquals("Which colour?", question.get("message").getAsString());
        assertTrue(question.getAsJsonObject("requestedSchema").getAsJsonObject("properties").has("q1"),
                question.toString());
        assertEquals("s1", question.get("sessionId").getAsString());

        var content = new JsonObject();
        content.addProperty("q1", "Red");
        controller.answerQuestion(question.get("id").getAsString(), "accept", content);

        var result = agent.awaitResponse().getAsJsonObject("result");
        assertEquals("accept", result.get("action").getAsString());
        assertEquals("Red", result.getAsJsonObject("content").get("q1").getAsString());
    }

    @Test
    void aDismissedQuestionIsDeclinedAndNotAccepted() throws Exception {
        controller = controllerStartingAnAgent();
        beforeTurn = () -> ask("{\"sessionId\":\"s1\",\"mode\":\"form\",\"message\":\"Which colour?\","
                + "\"requestedSchema\":{\"type\":\"object\",\"properties\":{"
                + "\"q1\":{\"type\":\"string\",\"enum\":[\"Blue\"]}}}}");
        holdTurn = true;

        controller.send("Hello", directory());
        var question = page.await("question");
        controller.answerQuestion(question.get("id").getAsString(), "decline", null);

        var result = agent.awaitResponse().getAsJsonObject("result");
        assertEquals("decline", result.get("action").getAsString());
        assertFalse(result.has("content"), result.toString());
    }

    @Test
    void anOpenQuestionIsDeclinedWhenTheViewGoesAway() throws Exception {
        controller = controllerStartingAnAgent();
        beforeTurn = () -> ask("{\"sessionId\":\"s1\",\"mode\":\"form\",\"message\":\"Which colour?\","
                + "\"requestedSchema\":{\"type\":\"object\",\"properties\":{}}}");
        holdTurn = true;

        controller.send("Hello", directory());
        page.await("question");

        // Closing the view must not leave the agent's turn waiting for an answer nobody will give.
        controller.dispose();
        assertEquals("decline", agent.awaitResponse().getAsJsonObject("result").get("action").getAsString());
    }

    @Test
    void aQuestionThatIsNotAFormIsDeclinedAndNotDrawn() throws Exception {
        controller = controllerStartingAnAgent();
        beforeTurn = () -> ask("{\"sessionId\":\"s1\",\"mode\":\"url\",\"message\":\"Sign in\","
                + "\"url\":\"https://example.invalid\"}");
        holdTurn = true;

        controller.send("Hello", directory());

        // The client announced forms only: a URL elicitation is declined at once, so the turn does not
        // wait, and no empty card is drawn for something the page cannot show.
        assertEquals("decline", agent.awaitResponse().getAsJsonObject("result").get("action").getAsString());
        assertFalse(page.received("question"), "A question card was drawn for a request that is not a form.");
    }

    @Test
    void theContextOfAMessageTravelsWithItAndIsSentAgainOnRetry() throws Exception {
        controller = controllerStartingAnAgent();
        var selection = ChatContext.selection("Parser.cs", "C:\\App\\Parser.cs", 7, "int Read() => 0;");
        var file = ChatContext.link("App", "C:\\App", null, null);

        controller.send("What does this do?", directory(), List.of(selection, file));

        // The text comes first, then one block per item, in the order the person added them.
        var prompt = agent.lastRequest("session/prompt").getAsJsonObject("params").getAsJsonArray("prompt");
        assertEquals(3, prompt.size(), prompt.toString());
        assertEquals("text", prompt.get(0).getAsJsonObject().get("type").getAsString());
        assertEquals("resource", prompt.get(1).getAsJsonObject().get("type").getAsString());
        assertEquals("resource_link", prompt.get(2).getAsJsonObject().get("type").getAsString());

        // The page is told what the message carried, so the bubble shows the files as well as the text.
        var user = page.await("user");
        assertEquals(2, user.getAsJsonArray("context").size(), user.toString());
    }

    @Test
    void fallsBackToTextForAnAgentWithoutEmbeddedContext() throws Exception {
        controller = controllerStartingAnAgent();
        initializeResult = "{\"protocolVersion\":1}";

        controller.send("", directory(), List.of(ChatContext.selection("Parser.cs", "C:\\App\\Parser.cs", 7, "unsaved")));
        var prompt = agent.lastRequest("session/prompt").getAsJsonObject("params").getAsJsonArray("prompt");

        assertEquals(1, prompt.size());
        assertEquals("text", prompt.get(0).getAsJsonObject().get("type").getAsString());
        assertEquals("Selection from C:\\App\\Parser.cs:7\n\nunsaved", prompt.get(0).getAsJsonObject().get("text").getAsString());
    }

    @Test
    void anIncompatibleProtocolVersionStopsBeforeSessionSetup() {
        controller = controllerStartingAnAgent();
        initializeResult = "{\"protocolVersion\":2}";

        controller.send("Hello", directory());

        var failure = page.await("error");
        assertEquals("session", failure.get("kind").getAsString());
        assertTrue(failure.toString().contains("Unsupported ACP protocol version: 2"), failure.toString());
        assertEquals(List.of("initialize"), agent.methods());
    }

    @Test
    void aSelectionAloneIsAMessage() throws Exception {
        controller = controllerStartingAnAgent();

        controller.send("", directory(), List.of(ChatContext.selection("Parser.cs", "C:\\App\\Parser.cs", 7, "x")));

        // An empty text is not sent as an empty text block: the selection is the whole message.
        var prompt = agent.lastRequest("session/prompt").getAsJsonObject("params").getAsJsonArray("prompt");
        assertEquals(1, prompt.size(), prompt.toString());
        assertEquals("resource", prompt.get(0).getAsJsonObject().get("type").getAsString());
    }

    @Test
    void anEmptyMessageWithoutContextIsNotSent() throws Exception {
        controller = controllerStartingAnAgent();

        controller.send("   ", directory());

        // Nothing is asked of the agent: no turn, and no empty bubble on the page.
        assertEquals(0, starts, "An empty message started the agent.");
        assertFalse(page.received("user"), "An empty message was drawn.");
    }

    @Test
    void theChatCanBeOpenedInAiClientAtItsProjectAndChat() throws Exception {
        controller = controllerStartingAnAgent();
        sessionResult = "{\"sessionId\":\"s1\",\"projectId\":\"p-1\","
                + "\"hostAddress\":\"http://127.0.0.1:52173/\"}";

        controller.send("Hello", directory());

        // The page gets the address of the chat in AI Client's own window, so the action is one click.
        assertEquals("http://127.0.0.1:52173/?project=p-1&chat=s1", page.await("session").get("openUrl").getAsString());
    }

    @Test
    void anAgentThatDoesNotSayWhereItsHostIsLeavesTheActionOut() throws Exception {
        controller = controllerStartingAnAgent();

        controller.send("Hello", directory());

        // No address means no action rather than a wrong page: the agent said nothing about a Host.
        assertFalse(page.await("session").has("openUrl"), "An address was invented.");
        assertNull(controller.openUrl());
    }

    @Test
    void aSessionWithoutAProjectStillOpensItsChat() throws Exception {
        controller = controllerStartingAnAgent();
        sessionResult = "{\"sessionId\":\"s1\",\"hostAddress\":\"http://127.0.0.1:52173\"}";

        controller.send("Hello", directory());

        // A chat without its project is still readable in AI Client's window; the missing slash is added.
        page.await("session");
        assertEquals("http://127.0.0.1:52173/?chat=s1", controller.openUrl());
    }

    @Test
    void theSessionIsGivenTheMcpServersTheWorkbenchHas() throws Exception {
        controller = controllerStartingAnAgent();

        controller.send("Hello", directory());

        // Whatever the workbench offers — here, none, because no Workmate is installed in the test runtime —
        // travels as the protocol's own list, so an agent that takes no servers still reads the request.
        var params = agent.lastRequest("session/new").getAsJsonObject("params");
        assertTrue(params.has("mcpServers"), params.toString());
        assertTrue(params.get("mcpServers").isJsonArray(), params.toString());
        assertEquals(directory(), params.get("cwd").getAsString());
    }

    @Test
    void theSessionIsGivenNoServerWhenWorkmateIsNotInstalled() throws Exception {
        controller = controllerStartingAnAgent();

        controller.send("Hello", directory());

        // A workbench without Workmate is not a broken one: the list is empty rather than holding an entry
        // the agent would try to reach and fail.
        assertEquals(0, agent.lastRequest("session/new").getAsJsonObject("params")
                .getAsJsonArray("mcpServers").size());
    }

    @Test
    void changingTheModeSendsSetModeAndRedrawsTheSettings() throws Exception {
        controller = controllerStartingAnAgent();
        sessionResult = SESSION_WITH_SETTINGS;

        controller.send("Hello", directory());
        var session = page.await("session");
        assertEquals("auto", session.getAsJsonObject("result").getAsJsonObject("modes").get("currentModeId").getAsString());

        // The turn's prompt is written by the chat on its own thread, so it can reach the agent after
        // the mode change if the test only waits for the session event. Waiting for it first makes the
        // expected order of the two requests the order they are actually sent in.
        agent.lastRequest("session/prompt");
        controller.choose("mode", "mode", "full-access");
        // Waiting for the request rather than reading the last one at once: the controller writes it on
        // its own thread, so the call returns before the agent has it.
        var sent = agent.lastRequest("session/set_mode").getAsJsonObject("params");
        assertEquals("session/set_mode", agent.methods().get(agent.methods().size() - 1));
        assertEquals("full-access", sent.get("modeId").getAsString(), sent.toString());
        assertEquals("s1", sent.get("sessionId").getAsString(), sent.toString());
    }

    @Test
    void changingAnOptionTakesTheNewValuesFromTheAgentsAnswer() throws Exception {
        controller = controllerStartingAnAgent();
        sessionResult = SESSION_WITH_SETTINGS;
        configResult = SESSION_WITH_SETTINGS.replace("\"currentValue\":\"auto\"", "\"currentValue\":\"ask\"")
                .replace("\"currentValue\":\"default\"", "\"currentValue\":\"medium\"");

        controller.send("Hello", directory());
        page.await("session");

        controller.choose("option", "reasoning", "medium");
        var sent = agent.lastRequest("session/set_config_option").getAsJsonObject("params");
        assertEquals("reasoning", sent.get("configId").getAsString(), sent.toString());
        assertEquals("medium", sent.get("value").getAsString(), sent.toString());

        // The page is told what the agent says the settings are now, not what was asked for.
        var settings = page.awaitType("settings", "settings").getAsJsonObject("settings");
        var options = settings.getAsJsonArray("configOptions");
        var reasoning = options.get(2).getAsJsonObject();
        assertEquals("medium", reasoning.get("currentValue").getAsString(), settings.toString());
    }

    @Test
    void aSettingTheAgentRefusesIsACardAndNotASilentChange() throws Exception {
        controller = controllerStartingAnAgent();
        sessionResult = SESSION_WITH_SETTINGS;
        settingsError = "'maximum' is not a reasoning level.";

        controller.send("Hello", directory());
        page.await("session");

        controller.choose("option", "reasoning", "maximum");
        var card = page.await("error");
        assertEquals("settings", card.get("kind").getAsString());
        assertTrue(card.get("text").getAsString().contains("not a reasoning level"), card.toString());
        assertFalse(card.get("retry").getAsBoolean(), card.toString());
    }

    @Test
    void aSettingBeforeTheSessionExistsChangesNothing() throws Exception {
        controller = controllerStartingAnAgent();

        // No turn has started, so there is no session and no agent to send a setting to.
        controller.choose("mode", "mode", "full-access");
        assertEquals(0, starts, "A setting must not start the agent.");
    }

    /** A session that offers the three settings the Host sends: the mode, the model and the reasoning. */
    private static final String SESSION_WITH_SETTINGS =
            "{\"sessionId\":\"s1\",\"modes\":{\"currentModeId\":\"auto\",\"availableModes\":["
            + "{\"id\":\"ask\",\"name\":\"Ask\"},{\"id\":\"auto\",\"name\":\"Auto\"},"
            + "{\"id\":\"full-access\",\"name\":\"Full access\"}]},\"configOptions\":["
            + "{\"id\":\"mode\",\"name\":\"Approval\",\"type\":\"select\",\"currentValue\":\"auto\","
            + "\"options\":[{\"value\":\"ask\",\"name\":\"Ask\"},{\"value\":\"auto\",\"name\":\"Auto\"}]},"
            + "{\"id\":\"model\",\"name\":\"Model\",\"type\":\"select\",\"currentValue\":\"default\","
            + "\"options\":[{\"value\":\"default\",\"name\":\"Default (Local)\"}]},"
            + "{\"id\":\"reasoning\",\"name\":\"Reasoning\",\"type\":\"select\",\"currentValue\":\"default\","
            + "\"options\":[{\"value\":\"default\",\"name\":\"Default\"},{\"value\":\"medium\",\"name\":\"Medium\"}]}]}";

    private void ask(String paramsJson) {
        try {
            agent.ask(paramsJson);
        } catch (IOException error) {
            throw new IllegalStateException(error);
        }
    }

    private ChatController controllerStartingAnAgent() {
        return new ChatController(page, () -> List.of("AI.Host.exe", "acp"),
                (command, directory, listener, log) -> {
                    starts++;
                    return connect(listener, log);
                });
    }

    /** A new fake agent, configured with what the test wants it to do. */
    private AcpClient connect(org.devteam.ai.acp.AcpListener listener, Consumer<String> log) throws IOException {
        agent = new FakeAgent();
        agent.initializeError = handshakeError;
        if (initializeResult != null) agent.initializeResult = initializeResult;
        agent.promptError = turnError;
        agent.hangUpOnPrompt = hangUpOnTurn;
        agent.holdPrompt = holdTurn;
        agent.beforePromptAnswer = beforeTurn;
        agent.sessionResult = sessionResult;
        agent.configResult = configResult;
        agent.settingsError = settingsError;
        return AcpClient.connect(agent.toClient(), agent.fromClient(), listener, log);
    }

    /** Sends an agent message the test needs before the turn ends; a failure of the fake is fatal. */
    private void send(String json) {
        try {
            agent.send(json);
        } catch (IOException error) {
            throw new IllegalStateException(error);
        }
    }

    private static String update(String text) {
        var body = new JsonObject();
        body.addProperty("jsonrpc", "2.0");
        body.addProperty("method", "session/update");
        return "{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"s1\","
                + "\"update\":{\"sessionUpdate\":\"agent_message_chunk\","
                + "\"content\":{\"type\":\"text\",\"text\":" + new com.google.gson.Gson().toJson(text) + "}}}}";
    }

    private static String directory() {
        return new File(System.getProperty("java.io.tmpdir")).getAbsolutePath();
    }

    /** The page's end: it collects the events the controller posts and waits for one of a type. */
    private static final class Recorder implements Consumer<JsonObject> {
        final BlockingQueue<JsonObject> events = new LinkedBlockingQueue<>();

        @Override
        public void accept(JsonObject event) {
            events.add(event);
        }

        /** The first event of {@code type}; fails the test after five seconds. */
        JsonObject await(String type) {
            var deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
            while (System.nanoTime() < deadline) {
                var event = next();
                if (type.equals(typeOf(event))) return event;
            }
            throw new AssertionError("No " + type + " event; the page saw " + events);
        }

        /** The type of an event, or null for the empty object that stands for "nothing yet". */
        private static String typeOf(JsonObject event) {
            return event.has("type") ? event.get("type").getAsString() : null;
        }
        /** The first event of {@code type} that carries {@code field}; other events are passed over. */
        JsonObject awaitType(String type, String field) {
            var deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
            while (System.nanoTime() < deadline) {
                var event = next();
                if (type.equals(typeOf(event)) && event.has(field)) return event;
            }
            throw new AssertionError("No " + type + " event with " + field + "; the page saw " + events);
        }

        /** Whether the page was told {@code type} in the events seen so far. */
        boolean received(String type) {
            return events.stream().anyMatch(event -> event.has("type") && type.equals(event.get("type").getAsString()));
        }

        /** Waits until the page is told the chat is free, or busy; fails after five seconds. */
        void awaitBusy(boolean value) {
            var deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
            while (System.nanoTime() < deadline) {
                var event = next();
                if ("busy".equals(typeOf(event)) && event.get("value").getAsBoolean() == value) return;
            }
            throw new AssertionError("The chat never became " + (value ? "busy" : "free") + "; the page saw " + events);
        }

        private JsonObject next() {
            try {
                var event = events.poll(100, TimeUnit.MILLISECONDS);
                // An empty object stands for "nothing yet": a quiet moment is not an event of the page.
                return event == null ? new JsonObject() : event;
            } catch (InterruptedException error) {
                Thread.currentThread().interrupt();
                throw new AssertionError("Interrupted while waiting for the page.", error);
            }
        }
    }
}
