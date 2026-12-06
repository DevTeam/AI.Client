package org.devteam.ai.ui;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.PipedInputStream;
import java.io.PipedOutputStream;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

/**
 * The agent's end of a pair of pipes. It answers the handshake by itself, so a test only says how
 * the turn ends, and records what the chat asked for. It stands in where a real process would be
 * started, which is what the controller does in the product.
 */
final class FakeAgent implements AutoCloseable {

    private final PipedInputStream fromAgent = new PipedInputStream(1 << 16);
    private final PipedOutputStream toAgent = new PipedOutputStream();
    private final Writer writer = new OutputStreamWriter(new PipedOutputStream(fromAgent), StandardCharsets.UTF_8);
    private final BlockingQueue<JsonObject> sent = new LinkedBlockingQueue<>();
    private final BlockingQueue<JsonObject> responses = new LinkedBlockingQueue<>();
    private final List<String> prompts = Collections.synchronizedList(new ArrayList<>());
    private final List<String> methods = Collections.synchronizedList(new ArrayList<>());
    private final BlockingQueue<String> cancellations = new LinkedBlockingQueue<>();

    /** The result of {@code session/new}: what the agent offers besides the session id. */
    volatile String sessionResult = "{\"sessionId\":\"s1\"}";
    /** The result of {@code session/set_config_option}: the configuration after the change. */
    volatile String configResult = "{\"configOptions\":[]}";
    /** An error message for {@code session/set_mode} and {@code session/set_config_option}, or null. */
    volatile String settingsError;
    /** The result of {@code session/prompt} unless a turn error is set. */
    volatile String promptResult = "{\"stopReason\":\"end_turn\"}";
    /** An error message for {@code session/prompt}, or null. */
    volatile String promptError;
    /** An error message for {@code initialize}, or null. */
    volatile String initializeError;
    volatile String initializeResult = "{\"protocolVersion\":1,\"agentCapabilities\":{\"promptCapabilities\":{\"embeddedContext\":true}}}";
    /** When true the agent closes its output instead of answering the turn: it "crashed". */    volatile boolean hangUpOnPrompt;
    /** When true the turn stays open until {@code session/cancel} arrives, which ends it as cancelled. */
    volatile boolean holdPrompt;
    /** Runs before the turn is answered, so a test can stream text or ask for permission first. */
    volatile Runnable beforePromptAnswer;

    private volatile JsonObject heldPrompt;
    private final java.util.concurrent.atomic.AtomicLong nextId = new java.util.concurrent.atomic.AtomicLong(100);

    FakeAgent() throws IOException {
        var fromClient = new PipedInputStream(toAgent, 1 << 16);
        var reader = new Thread(() -> serve(fromClient), "fake agent");
        reader.setDaemon(true);
        reader.start();
    }

    /** The client's end of the streams, as {@code AcpClient.start} hands them over after a process starts. */
    PipedInputStream toClient() {
        return fromAgent;
    }

    /** The client writes here. */
    PipedOutputStream fromClient() {
        return toAgent;
    }

    /** What the agent says unsolicited: a {@code session/update}, for example. */
    void send(String json) throws IOException {
        writer.write(JsonParser.parseString(json).toString() + "\n");
        writer.flush();
    }

    /** The texts of the prompts the client sent, in order. */
    List<String> prompts() {
        return new ArrayList<>(prompts);
    }

    /**
     * Asks the client a question the way the agent does: an {@code elicitation/create} request whose
     * answer is a response, not a request of its own.
     */
    void ask(String paramsJson) throws IOException {
        var line = "{\"jsonrpc\":\"2.0\",\"id\":" + nextId.incrementAndGet() + ",\"method\":\"elicitation/create\",\"params\":"
                + paramsJson + "}";
        send(line);
    }

    /** The client's answer to the last question; fails the test after five seconds. */
    JsonObject awaitResponse() throws InterruptedException {
        var answer = responses.poll(5, TimeUnit.SECONDS);
        if (answer == null) throw new AssertionError("The client never answered the question.");
        return answer;
    }

    /** The methods the client called, in order: {@code initialize}, {@code session/new}, ... */
    List<String> methods() {
        return new ArrayList<>(methods);
    }

    /** The last request the client sent with that method; fails the test after five seconds. */
    JsonObject lastRequest(String method) throws InterruptedException {
        var deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
        while (System.nanoTime() < deadline) {
            JsonObject found = null;
            for (var message : sent) {
                if (message.has("method") && method.equals(message.get("method").getAsString()) && message.has("id")) found = message;
            }
            if (found != null) return found;
            Thread.sleep(10);
        }
        throw new AssertionError("The client never sent " + method + ".");
    }

    /** The session id of the next {@code session/cancel}; fails the test after five seconds. */
    String awaitCancel() throws InterruptedException {
        var session = cancellations.poll(5, TimeUnit.SECONDS);
        if (session == null) throw new AssertionError("The client never cancelled the turn.");
        return session;
    }

    /** Closes the agent's output: the client sees the connection end. */
    void hangUp() {
        try {
            writer.close();
        } catch (IOException error) {
            // Already closed.
        }
    }

    @Override
    public void close() {
        hangUp();
    }

    private void serve(InputStream input) {
        try (var lines = new BufferedReader(new InputStreamReader(input, StandardCharsets.UTF_8))) {
            String line;
            while ((line = lines.readLine()) != null) {
                if (line.isBlank()) continue;
                var message = JsonParser.parseString(line).getAsJsonObject();
                var method = message.has("method") ? message.get("method").getAsString() : null;
                if (method == null) {
                    // An answer to a question this agent asked.
                    responses.add(message);
                    continue;
                }
                if (message.has("id")) {
                    // Recorded before the message is published and before it is answered: a test that
                    // sees the request in {@code sent} must also see its method in {@code methods}.
                    methods.add(method);
                }
                sent.add(message);
                if (message.has("id")) {
                    answer(message, method);
                } else if ("session/cancel".equals(method)) {
                    cancelled(message);
                }
            }
        } catch (IOException | RuntimeException error) {
            // The client closed its end; the test is done with this agent.
        }
    }

    private void answer(JsonObject request, String method) throws IOException {
        switch (method) {
            case "initialize":
                if (initializeError != null) {
                    error(request, initializeError);
                } else {
                    result(request, initializeResult);
                }
                break;
            case "session/new":
                result(request, sessionResult);
                break;
            case "session/set_mode":
                if (settingsError != null) error(request, settingsError);
                else result(request, "{}");
                break;
            case "session/set_config_option":
                if (settingsError != null) error(request, settingsError);
                else result(request, configResult);
                break;
            case "session/prompt":
                var content = request.getAsJsonObject("params").getAsJsonArray("prompt").get(0).getAsJsonObject();
                prompts.add(content.get("text").getAsString());
                var before = beforePromptAnswer;
                if (before != null) before.run();
                if (hangUpOnPrompt) {
                    hangUp();
                } else if (promptError != null) {
                    error(request, promptError);
                } else if (holdPrompt) {
                    heldPrompt = request;
                } else {
                    result(request, promptResult);
                }
                break;
            default:
                // Any other request needs no answer in these tests.
                break;
        }
    }

    /** The turn the client cancelled ends the way the protocol says: with the cancelled stop reason. */
    private void cancelled(JsonObject notification) throws IOException {
        var params = notification.getAsJsonObject("params");
        cancellations.add(params.has("sessionId") ? params.get("sessionId").getAsString() : "");
        var held = heldPrompt;
        heldPrompt = null;
        if (held != null) result(held, "{\"stopReason\":\"cancelled\"}");
    }

    private void result(JsonObject request, String json) throws IOException {
        send("{\"jsonrpc\":\"2.0\",\"id\":" + request.get("id") + ",\"result\":" + json + "}");
    }

    private void error(JsonObject request, String message) throws IOException {
        var body = new JsonObject();
        body.addProperty("code", -32603);
        body.addProperty("message", message);
        send("{\"jsonrpc\":\"2.0\",\"id\":" + request.get("id") + ",\"error\":" + body + "}");
    }
}
