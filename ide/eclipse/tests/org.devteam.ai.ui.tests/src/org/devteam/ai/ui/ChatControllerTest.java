package org.devteam.ai.ui;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.File;
import java.io.IOException;
import java.util.List;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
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
    private volatile String turnError;
    private volatile boolean hangUpOnTurn;
    private volatile boolean holdTurn;
    private volatile Runnable beforeTurn;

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
        agent.promptError = turnError;
        agent.hangUpOnPrompt = hangUpOnTurn;
        agent.holdPrompt = holdTurn;
        agent.beforePromptAnswer = beforeTurn;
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
                if (type.equals(event.get("type").getAsString())) return event;
            }
            throw new AssertionError("No " + type + " event; the page saw " + events);
        }

        /** Waits until the page is told the chat is free, or busy; fails after five seconds. */
        void awaitBusy(boolean value) {
            var deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
            while (System.nanoTime() < deadline) {
                var event = next();
                if ("busy".equals(event.get("type").getAsString()) && event.get("value").getAsBoolean() == value) return;
            }
            throw new AssertionError("The chat never became " + (value ? "busy" : "free") + "; the page saw " + events);
        }

        private JsonObject next() {
            try {
                var event = events.poll(100, TimeUnit.MILLISECONDS);
                if (event == null) return new JsonObject();
                return event;
            } catch (InterruptedException error) {
                Thread.currentThread().interrupt();
                throw new AssertionError("Interrupted while waiting for the page.", error);
            }
        }
    }
}
