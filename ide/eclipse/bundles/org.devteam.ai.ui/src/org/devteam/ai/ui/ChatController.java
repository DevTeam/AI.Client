package org.devteam.ai.ui;

import java.io.File;
import java.io.IOException;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.ConcurrentHashMap;
import java.util.function.Consumer;
import java.util.function.Supplier;

import org.devteam.ai.acp.AcpClient;
import org.devteam.ai.acp.AcpListener;
import org.devteam.ai.acp.JsonRpcError;
import org.devteam.ai.acp.PermissionOption;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;

/**
 * One chat of the view: the agent process, its session and the turn in flight. Everything the page
 * should show is posted to it as an event object; the page decides how to draw it.
 */
final class ChatController implements AcpListener {

    private final Consumer<JsonObject> page;
    private final Supplier<List<String>> command;
    private final Map<String, CompletableFuture<String>> permissions = new ConcurrentHashMap<>();
    private AcpClient client;
    private String sessionId;
    private String sessionDirectory;
    private boolean busy;

    /**
     * @param page    receives the events to show; called from any thread
     * @param command the agent's command line, read when the agent is started
     */
    ChatController(Consumer<JsonObject> page, Supplier<List<String>> command) {
        this.page = page;
        this.command = command;
    }

    /** Sends a message in a session for {@code directory}, starting the agent and the session when needed. */
    synchronized void send(String text, String directory) {
        if (busy || text == null || text.isBlank()) return;
        busy = true;
        post(event("user").apply(e -> e.addProperty("text", text)));
        post(event("busy").apply(e -> e.addProperty("value", true)));
        session(directory)
                .thenCompose(session -> {
                    var content = new JsonArray();
                    content.add(AcpClient.text(text));
                    return client.prompt(session, content);
                })
                .whenComplete((stopReason, error) -> {
                    synchronized (this) {
                        busy = false;
                    }
                    if (error != null) post(event("error").apply(e -> e.addProperty("text", describe(error))));
                    else post(event("turnEnd").apply(e -> e.addProperty("stopReason", stopReason)));
                    post(event("busy").apply(e -> e.addProperty("value", false)));
                });
    }

    synchronized void cancel() {
        if (!busy || client == null || sessionId == null) return;
        try {
            client.cancel(sessionId);
        } catch (IOException error) {
            post(event("error").apply(e -> e.addProperty("text", "Could not stop the turn: " + error.getMessage())));
        }
    }

    /** The person picked an option of a permission card, or dismissed it with null. */
    void answerPermission(String id, String optionId) {
        var pending = permissions.remove(id);
        if (pending != null) pending.complete(optionId);
    }

    /** The next message starts a new session; the agent keeps running. */
    synchronized void newChat() {
        if (busy) return;
        sessionId = null;
        post(event("reset"));
    }

    synchronized void dispose() {
        permissions.values().forEach(pending -> pending.complete(null));
        permissions.clear();
        if (client != null) client.close();
        client = null;
    }

    @Override
    public void update(String session, JsonObject update) {
        if (session != null && !session.equals(sessionId)) return;
        post(event("update").apply(e -> e.add("update", update)));
    }

    @Override
    public CompletableFuture<String> requestPermission(String session, JsonObject toolCall, List<PermissionOption> options) {
        var id = UUID.randomUUID().toString();
        var answer = new CompletableFuture<String>();
        permissions.put(id, answer);
        var list = new JsonArray();
        for (var option : options) {
            var item = new JsonObject();
            item.addProperty("id", option.id());
            item.addProperty("name", option.name());
            item.addProperty("allows", option.allows());
            list.add(item);
        }
        post(event("permission").apply(e -> {
            e.addProperty("id", id);
            e.add("toolCall", toolCall);
            e.add("options", list);
        }));
        return answer;
    }

    @Override
    public void closed() {
        synchronized (this) {
            client = null;
            sessionId = null;
        }
        permissions.values().forEach(pending -> pending.complete(null));
        permissions.clear();
        post(event("status").apply(e -> e.addProperty("text", "The agent stopped. The next message starts it again.")));
    }

    private synchronized CompletableFuture<String> session(String directory) {
        if (client != null && client.isAlive() && sessionId != null && directory.equals(sessionDirectory)) {
            return CompletableFuture.completedFuture(sessionId);
        }

        CompletableFuture<Void> ready;
        if (client == null || !client.isAlive()) {
            var line = command.get();
            try {
                client = AcpClient.start(line, new File(directory), this, ChatController::agentLog);
            } catch (IOException error) {
                return CompletableFuture.failedFuture(new IOException(
                        "Could not start the agent " + String.join(" ", line) + ": " + error.getMessage()
                                + ". Set its command in Preferences > AI Client.", error));
            }
            post(event("status").apply(e -> e.addProperty("text", "Starting the agent…")));
            ready = client.initialize("AI Client for Eclipse", version()).thenAccept(result -> { });
        } else {
            ready = CompletableFuture.completedFuture(null);
        }

        var started = client;
        return ready
                .thenCompose(ignored -> started.newSession(directory, new JsonArray()))
                .thenApply(result -> {
                    synchronized (this) {
                        sessionId = result.get("sessionId").getAsString();
                        sessionDirectory = directory;
                    }
                    post(event("session").apply(e -> {
                        e.addProperty("directory", directory);
                        e.add("result", result);
                    }));
                    return sessionId;
                });
    }

    private void post(JsonObject event) {
        page.accept(event);
    }

    private static Event event(String type) {
        var event = new JsonObject();
        event.addProperty("type", type);
        return new Event(event);
    }

    /** A small builder so an event and its fields read as one expression. */
    private record Event(JsonObject value) {
        JsonObject apply(Consumer<JsonObject> fields) {
            fields.accept(value);
            return value;
        }
    }

    private void post(Event event) {
        post(event.value());
    }

    private static String describe(Throwable error) {
        var cause = error instanceof CompletionException && error.getCause() != null ? error.getCause() : error;
        return cause instanceof JsonRpcError rpc ? rpc.getMessage() : String.valueOf(cause.getMessage());
    }

    /** The agent's standard error: its own "ACP:" diagnostics go to the error log, the Host's chatter does not. */
    private static void agentLog(String line) {
        if (line.startsWith("ACP:")) Activator.warn(line);
    }

    private static String version() {
        var plugin = Activator.getDefault();
        return plugin == null ? "0" : plugin.getBundle().getVersion().toString();
    }
}
