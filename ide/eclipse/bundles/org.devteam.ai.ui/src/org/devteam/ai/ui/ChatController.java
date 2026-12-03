package org.devteam.ai.ui;

import java.io.File;
import java.io.IOException;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Deque;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.ConcurrentHashMap;
import java.util.function.BooleanSupplier;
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
 *
 * <p>A failure is an event of its own: a kind, a title, the message, a hint about what to do, the
 * technical details and whether the message can be sent again. The page draws it as a card, so a
 * failure never disappears into the log as one more line. Whatever the agent streamed before it
 * failed stays on the page: the card is added after it.
 */
final class ChatController implements AcpListener {

    /** Starts the agent. A seam, so a test can hand the chat a connection on pipes instead of a process. */
    @FunctionalInterface
    interface AgentStarter {
        AcpClient start(List<String> command, File directory, AcpListener listener, Consumer<String> log) throws IOException;
    }

    @FunctionalInterface
    interface HostCommand {
        List<String> command(boolean workspaceData) throws IOException;
    }

    /** How much of the agent's standard error is kept for the details of a card. */
    private static final int KEPT_AGENT_LINES = 8;
    private static final int MAX_DETAIL_CHARS = 400;

    private final Consumer<JsonObject> page;
    private final Supplier<List<String>> command;
    private final AgentStarter starter;
    private final BooleanSupplier workspaceData;
    private final HostCommand hostCommand;
    private final Map<String, CompletableFuture<String>> permissions = new ConcurrentHashMap<>();
    private final Map<String, CompletableFuture<JsonObject>> questions = new ConcurrentHashMap<>();
    private final Deque<String> agentOutput = new ArrayDeque<>();
    private AcpClient client;
    private Boolean clientWorkspaceData;
    private String sessionId;
    private String sessionDirectory;
    /** The settings the session offered, so a change can be sent without asking the agent for them again. */
    private JsonObject sessionSettings;
    private String lastText;
    private String lastDirectory;
    /** The context items the last message carried, so a retry sends the same files and selections again. */
    private List<JsonObject> lastContext = List.of();
    /** Where the session's chat can be opened in full: the Host's address and the project the agent named. */
    private String hostAddress;
    private String projectId;
    private boolean busy;
    private boolean promptSent;
    /** The user asked to stop this turn, possibly before its prompt was sent. */
    private boolean stopRequested;

    /**
     * @param page    receives the events to show; called from any thread
     * @param command the agent's command line, read when the agent is started
     */
    ChatController(Consumer<JsonObject> page, Supplier<List<String>> command) {
        this(page, command, AcpClient::start);
    }

    ChatController(Consumer<JsonObject> page, Supplier<List<String>> command, AgentStarter starter) {
        this(page, command, starter, AgentPreferences::usesWorkspaceData, BundledHost::command);
    }

    ChatController(Consumer<JsonObject> page, Supplier<List<String>> command, AgentStarter starter,
            BooleanSupplier workspaceData, HostCommand hostCommand) {
        this.page = page;
        this.command = command;
        this.starter = starter;
        this.workspaceData = workspaceData;
        this.hostCommand = hostCommand;
    }

    /** Sends a message in a session for {@code directory}, starting the agent and the session when needed. */
    synchronized void send(String text, String directory) {
        send(text, directory, List.of());
    }

    /**
     * Sends a message with the context the person added to it: files, directories and selections, as the
     * items {@link ChatContext} offers. The text may be empty then — a selection alone is a message.
     */
    synchronized void send(String text, String directory, List<JsonObject> context) {
        var items = context == null ? List.<JsonObject>of() : List.copyOf(context);
        if (busy || (text == null || text.isBlank()) && items.isEmpty()) return;
        turn(text == null ? "" : text, directory, items);
    }

    /** Sends the message of the failed turn again; the page drops the cards of that attempt. */
    synchronized void retry() {
        if (busy || lastText == null) return;
        post(event("retry"));
        turn(lastText, lastDirectory, lastContext);
    }

    void cancel() {
        AcpClient started;
        String session;
        synchronized (this) {
            if (!busy || stopRequested) return;
            stopRequested = true;
            if (!promptSent || client == null || sessionId == null) return;
            started = client;
            session = sessionId;
        }
        try {
            started.cancel(session);
            cancelPermissions();
        } catch (IOException error) {
            postFailure("cancel", "The turn could not be stopped", friendly(causeMessage(error)),
                    "Close the view to stop the agent, or wait for the turn to end by itself.", false,
                    List.of(describe(error)));
        }
    }

    /** The person picked an option of a permission card, or dismissed it with null. */
    void answerPermission(String id, String optionId) {
        var pending = permissions.remove(id);
        if (pending != null) pending.complete(optionId);
    }

    /**
     * The person filled in a question card: {@code action} is {@code accept} with the form's content in
     * {@code content}, or {@code decline} when they dismissed it and left the choice to the model.
     */
    void answerQuestion(String id, String action, JsonObject content) {
        var pending = questions.remove(id);
        if (pending == null) return;
        var result = new JsonObject();
        result.addProperty("action", content == null || "decline".equals(action) ? "decline" : "accept");
        if (content != null && (action == null || !"decline".equals(action))) result.add("content", content);
        pending.complete(result);
    }

    /** The next message starts a new session and can select a different Host data directory. */
    synchronized void newChat() {
        if (busy) return;
        sessionId = null;
        sessionDirectory = null;
        sessionSettings = null;
        hostAddress = null;
        projectId = null;
        lastText = null;
        lastDirectory = null;
        lastContext = List.of();
        post(event("reset"));
    }

    /**
     * The person changed a setting of the session. {@code kind} is <em>mode</em> — the approval mode, which
     * the protocol sends as {@code session/set_mode} — or <em>option</em>, a configuration option such as the
     * model or the reasoning level. An agent that offers no such setting is one the person cannot change:
     * this is a no-op then, not a failure.
     */
    void choose(String kind, String id, String value) {
        if (kind == null || id == null || value == null) return;
        AcpClient started;
        String session;
        synchronized (this) {
            started = client;
            session = sessionId;
            if (started == null || session == null) return;
        }
        var change = "mode".equals(kind) ? started.setMode(session, value) : started.setConfigOption(session, id, value);
        change.whenComplete((result, error) -> {
            // A setting is small enough to wait for: its answer says whether the agent took it.
            if (error != null) {
                var cause = unwrap(error);
                postFailure("settings", "The setting was not changed", friendly(causeMessage(cause)),
                        "The agent refused it. The chat still uses what it had.", false, List.of(describe(cause)));
                return;
            }
            synchronized (this) {
                sessionSettings = result == null ? null : result.deepCopy();
            }
            post(event("settings").apply(e -> e.add("settings", sessionSettingsOrEmpty())));
        });
    }

    /** The setting the session last described, or an empty object before one exists. */
    private synchronized JsonObject sessionSettingsOrEmpty() {
        return sessionSettings == null ? new JsonObject() : sessionSettings.deepCopy();
    }

    synchronized void dispose() {
        cancelPermissions();
        declineQuestions();
        var ended = client;
        client = null;
        sessionId = null;
        sessionDirectory = null;
        hostAddress = null;
        projectId = null;
        lastText = null;
        lastDirectory = null;
        lastContext = List.of();
        // The client is dropped first, so closed() does not report this close as the agent's failure.
        if (ended != null) ended.close();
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
        synchronized (this) {
            if (stopRequested) return CompletableFuture.completedFuture(null);
            permissions.put(id, answer);
        }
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
    public CompletableFuture<JsonObject> requestElicitation(String session, JsonObject request) {
        var mode = request.has("mode") && request.get("mode").isJsonPrimitive() ? request.get("mode").getAsString() : null;
        if (mode != null && !"form".equals(mode)) {
            // Only forms were announced; anything else (a URL, a richer dialog) is declined at once
            // instead of being drawn as an empty card.
            var declined = new JsonObject();
            declined.addProperty("action", "decline");
            return CompletableFuture.completedFuture(declined);
        }
        var id = UUID.randomUUID().toString();
        var answer = new CompletableFuture<JsonObject>();
        questions.put(id, answer);
        post(event("question").apply(e -> {
            e.addProperty("id", id);
            // The agent's own form: message, requestedSchema and anything else the page may want.
            request.entrySet().forEach(field -> e.add(field.getKey(), field.getValue()));
        }));
        return answer;
    }

    @Override
    public void closed() {
        AcpClient ended;
        synchronized (this) {
            ended = client;
            client = null;
            sessionId = null;
            sessionDirectory = null;
        }
        cancelPermissions();
        declineQuestions();
        if (ended != null) {
            // The turn in flight fails on its own and gets its own card; this line tells the person
            // what the next message will do, without taking the turn's place.
            post(event("status").apply(e -> e.addProperty("text", "The agent stopped. The next message starts it again.")));
        }
    }

    private void cancelPermissions() {
        permissions.forEach((id, pending) -> {
            if (permissions.remove(id, pending)) pending.complete(null);
        });
    }

    /** A question whose card can no longer be answered is declined, so the agent's turn does not wait forever. */
    private void declineQuestions() {
        var declined = new JsonObject();
        declined.addProperty("action", "decline");
        questions.values().forEach(pending -> pending.complete(declined));
        questions.clear();
    }

    private void turn(String text, String directory, List<JsonObject> context) {
        lastText = text;
        lastDirectory = directory;
        lastContext = context;
        stopRequested = false;
        promptSent = false;
        busy = true;
        post(event("user").apply(e -> {
            e.addProperty("text", text);
            // The items the message carries, so the page shows what was sent with it rather than only the text.
            var items = new JsonArray();
            context.forEach(items::add);
            e.add("context", items);
        }));
        post(event("busy").apply(e -> e.addProperty("value", true)));
        session(directory)
                .thenCompose(session -> prompt(session, text, context))
                .whenComplete((stopReason, error) -> {
                    // The message is no longer in flight when the page hears about the failure, so the
                    // retry button it draws is already usable.
                    synchronized (this) {
                        busy = false;
                    }
                    if (error != null) postTurnFailure(error);
                    else post(event("turnEnd").apply(e -> e.addProperty("stopReason", stopReason)));
                    post(event("busy").apply(e -> e.addProperty("value", false)));
                });
    }

    private CompletableFuture<String> prompt(String session, String text, List<JsonObject> context) {
        AcpClient started;
        synchronized (this) {
            started = client;
        }
        if (started == null) {
            return CompletableFuture.failedFuture(new IOException("The agent closed the connection."));
        }
        var content = new JsonArray();
        if (!text.isBlank()) content.add(AcpClient.text(text));
        for (var item : context) {
            var block = ChatContext.block(item, started.supportsEmbeddedContext());
            if (block != null) content.add(block);
        }
        CompletableFuture<String> answer;
        boolean stop;
        synchronized (this) {
            if (started != client) {
                return CompletableFuture.failedFuture(new IOException("The agent closed the connection."));
            }
            answer = started.prompt(session, content);
            promptSent = true;
            stop = stopRequested;
        }
        if (stop) {
            try {
                started.cancel(session);
                cancelPermissions();
            } catch (IOException error) {
                return CompletableFuture.failedFuture(error);
            }
        }
        return answer;
    }

    /**
     * The MCP servers this session is given. Workmate's is the one that matters for 1C:EDT: its tools are
     * what the model would otherwise not reach. A server that is off, unconfigured or absent adds no entry,
     * which leaves the chat as it was rather than failing the session; the view says why instead.
     */
    private static JsonArray servers() {
        var servers = new JsonArray();
        var workmate = WorkmateServers.entry();
        if (workmate != null) servers.add(workmate);
        return servers;
    }

    private synchronized CompletableFuture<String> session(String directory) {
        if (client != null && client.isAlive() && sessionId != null && directory.equals(sessionDirectory)) {
            return CompletableFuture.completedFuture(sessionId);
        }

        if (client != null && clientWorkspaceData != null && clientWorkspaceData != workspaceData.getAsBoolean()) {
            discard(client);
        }

        CompletableFuture<Void> ready;
        if (client == null || !client.isAlive()) {
            var line = command.get();
            forgetAgentOutput();
            try {
                Boolean selectedWorkspaceData = null;
                if (line.isEmpty()) {
                    selectedWorkspaceData = workspaceData.getAsBoolean();
                    line = hostCommand.command(selectedWorkspaceData);
                }
                client = starter.start(line, new File(directory), this, this::agentLog);
                clientWorkspaceData = selectedWorkspaceData;
            } catch (IOException error) {
                return CompletableFuture.failedFuture(new StartFailure(line, error));
            }
            post(event("status").apply(e -> e.addProperty("text", "Starting the agent…")));
            ready = client.initialize("AI Client for Eclipse", version()).thenAccept(result -> { });
        } else {
            ready = CompletableFuture.completedFuture(null);
        }

        var started = client;
        return ready
                .thenCompose(ignored -> started.newSession(directory, started.supportsHttpMcp() ? servers() : new JsonArray()))
                .handle((result, error) -> {
                    if (error != null) {
                        // A connection the agent refused, or one that broke during the handshake, is of
                        // no use to the next attempt: drop it, so the next message starts a new agent.
                        discard(started);
                        throw new CompletionException(new SessionFailure(unwrap(error)));
                    }
                    synchronized (this) {
                        sessionId = result.get("sessionId").getAsString();
                        sessionDirectory = directory;
                        sessionSettings = result.deepCopy();
                        // The agent's own additions: where this chat can be opened in full. A client that
                        // does not send them is one without the action, not a failure.
                        hostAddress = text(result, "hostAddress");
                        projectId = text(result, "projectId");
                    }
                    post(event("session").apply(e -> {
                        e.addProperty("directory", directory);
                        e.add("result", result);
                        // Left out rather than sent as null: the page hides the action when there is no page.
                        if (openUrl() != null) e.addProperty("openUrl", openUrl());
                    }));
                    return sessionId;
                });
    }

    /**
     * Where the chat of this session is in AI Client's own window: the Web app of the Host it belongs to,
     * at the project and chat. Null until a session exists, or for an agent that does not say where its
     * Host is — the action is disabled then rather than opening a wrong page.
     */
    synchronized String openUrl() {
        if (hostAddress == null || sessionId == null) return null;
        var base = hostAddress.endsWith("/") ? hostAddress : hostAddress + "/";
        // The chat always comes; the project only when the agent named one, which it does less often for a
        // session loaded from another client. Each value is escaped, because an agent's answer is its own.
        var query = projectId == null
                ? "?chat=" + encode(sessionId)
                : "?project=" + encode(projectId) + "&chat=" + encode(sessionId);
        return base + query;
    }

    private static String encode(String value) {
        return java.net.URLEncoder.encode(value, java.nio.charset.StandardCharsets.UTF_8);
    }

    private void discard(AcpClient used) {
        synchronized (this) {
            if (client != used) return;
            client = null;
            sessionId = null;
            sessionDirectory = null;
            sessionSettings = null;
            hostAddress = null;
            projectId = null;
        }
        used.close();
    }

    private void postTurnFailure(Throwable error) {
        var cause = unwrap(error);
        if (cause instanceof StartFailure start) {
            postFailure("start", "The agent could not be started", friendly(causeMessage(cause)),
                    "Set the agent's executable in Preferences > AI Client, then retry.", true,
                    List.of("Command: " + start.commandLine(), describe(unwrap(start.getCause() == null ? start : start.getCause()))));
        } else if (cause instanceof SessionFailure session) {
            postSessionFailure(session.getCause() == null ? session : session.getCause());
        } else if (cause instanceof JsonRpcError rpc) {
            // The agent answered with an error: its own message is the one the person needs to see.
            postFailure("turn", "The turn failed", friendly(rpc.getMessage()),
                    "The conversation is kept. Check the model connection in AI Client, then retry.", true,
                    List.of("JSON-RPC error " + rpc.code()));
        } else if (isConnectionLoss(cause)) {
            postFailure("connection", "The agent stopped", friendly(causeMessage(cause)),
                    "Its last output is below. Retrying starts the agent again.", true, List.of(describe(cause)));
        } else {
            postFailure("turn", "The turn failed", friendly(causeMessage(cause)),
                    "The conversation is kept. Retrying sends the message again.", true, List.of(describe(cause)));
        }
    }

    /** The agent runs but the chat could not be started: a handshake it refused, or a connection it dropped. */
    private void postSessionFailure(Throwable cause) {
        if (isConnectionLoss(cause)) {
            postFailure("connection", "The agent stopped", friendly(causeMessage(cause)),
                    "Its last output is below. Retrying starts the agent again.", true, List.of(describe(cause)));
        } else if (cause instanceof JsonRpcError rpc) {
            postFailure("session", "The chat could not be started", friendly(rpc.getMessage()),
                    "The agent refused the handshake. Check its settings in AI Client, then retry.", true,
                    List.of("JSON-RPC error " + rpc.code()));
        } else {
            postFailure("session", "The chat could not be started", friendly(causeMessage(cause)),
                    "The agent may speak another version of the protocol. Check its settings in AI Client, then retry.",
                    true, List.of(describe(cause)));
        }
    }

    private void postFailure(String kind, String title, String text, String hint, boolean retry, List<String> details) {
        var lines = new JsonArray();
        details.stream().filter(line -> line != null && !line.isBlank()).forEach(lines::add);
        agentOutputLines().forEach(lines::add);
        post(event("error").apply(e -> {
            e.addProperty("kind", kind);
            e.addProperty("title", title);
            e.addProperty("text", text);
            e.addProperty("hint", hint);
            e.addProperty("retry", retry && lastText != null);
            e.add("details", lines);
        }));
    }

    /** A connection that ended under the turn: the agent's process died, or it closed its output. */
    private boolean isConnectionLoss(Throwable cause) {
        if (!(cause instanceof IOException)) return false;
        var message = cause.getMessage();
        return (message != null && message.startsWith("The agent closed the connection")) || !clientRunning();
    }

    private boolean clientRunning() {
        synchronized (this) {
            return client != null && client.isAlive();
        }
    }

    /** The agent's standard error: its own "ACP:" diagnostics go to the error log, the rest stays for a card. */
    private void agentLog(String line) {
        rememberAgentOutput(line);
        if (line != null && line.startsWith("ACP:")) Activator.warn(line);
    }

    private void rememberAgentOutput(String line) {
        if (line == null) return;
        var trimmed = line.strip();
        if (trimmed.isEmpty()) return;
        if (trimmed.length() > MAX_DETAIL_CHARS) trimmed = trimmed.substring(0, MAX_DETAIL_CHARS) + "…";
        synchronized (agentOutput) {
            agentOutput.addLast(trimmed);
            while (agentOutput.size() > KEPT_AGENT_LINES) agentOutput.removeFirst();
        }
    }

    private List<String> agentOutputLines() {
        synchronized (agentOutput) {
            return new ArrayList<>(agentOutput);
        }
    }

    private void forgetAgentOutput() {
        synchronized (agentOutput) {
            agentOutput.clear();
        }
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

    private static Throwable unwrap(Throwable error) {
        return error instanceof CompletionException && error.getCause() != null ? error.getCause() : error;
    }

    /** A string field of a JSON object, or null when it is absent or not a string. */
    private static String text(JsonObject object, String property) {
        return object != null && object.has(property) && object.get(property).isJsonPrimitive()
                ? object.get(property).getAsString()
                : null;
    }

    private static String causeMessage(Throwable error) {
        var message = error.getMessage();
        return message == null || message.isBlank() ? error.getClass().getSimpleName() : message;
    }

    /** What the transport says when the client can no longer reach the agent does not read well on its own. */
    private static String friendly(String message) {
        if (message == null || message.isBlank()) return "The agent gave no reason.";
        if (message.startsWith("The agent closed the connection")) {
            return "The agent closed the connection before the turn ended.";
        }
        return message;
    }

    private static String describe(Throwable error) {
        var message = causeMessage(error);
        return message.equals(error.getClass().getSimpleName()) ? message : error.getClass().getSimpleName() + ": " + message;
    }

    private static String version() {
        var plugin = Activator.getDefault();
        return plugin == null ? "0" : plugin.getBundle().getVersion().toString();
    }

    /** The agent runs, but {@code initialize} or {@code session/new} failed; the cause is the agent's answer. */
    private static final class SessionFailure extends RuntimeException {
        private static final long serialVersionUID = 1L;

        SessionFailure(Throwable cause) {
            super(causeMessage(cause), cause);
        }
    }

    /** The agent could not be started at all: there is no process, and the card shows the command that failed. */
    private static final class StartFailure extends IOException {
        private static final long serialVersionUID = 1L;

        private final String commandLine;

        StartFailure(List<String> command, IOException cause) {
            super(friendly(causeMessage(cause)), cause);
            this.commandLine = String.join(" ", command);
        }

        String commandLine() {
            return commandLine;
        }
    }
}
