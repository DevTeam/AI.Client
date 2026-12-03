package org.devteam.ai.acp;

import java.io.BufferedReader;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CompletableFuture;
import java.util.function.Consumer;

import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;

/**
 * The client side of the Agent Client Protocol (version 1): starts an agent process, or takes the
 * streams of one, and speaks to it. It knows nothing of Eclipse.
 */
public final class AcpClient implements AutoCloseable {

    public static final int PROTOCOL_VERSION = 1;

    private final JsonRpcConnection connection;
    private final Process process;

    AcpClient(InputStream fromAgent, OutputStream toAgent, Process process, AcpListener listener, Consumer<String> log) {
        this.process = process;
        this.connection = new JsonRpcConnection(fromAgent, toAgent,
                (method, params) -> handle(listener, method, params),
                (method, params) -> {
                    if ("session/update".equals(method)) {
                        listener.update(string(params, "sessionId"), params.has("update") ? params.getAsJsonObject("update") : new JsonObject());
                    }
                },
                log);
        connection.start().thenRun(listener::closed);
    }

    /**
     * Starts the agent: {@code command} is the executable and its arguments, for example
     * {@code AI.Host.exe acp}. Its standard error goes to {@code log}, line by line.
     */
    public static AcpClient start(List<String> command, File workingDirectory, AcpListener listener, Consumer<String> log)
            throws IOException {
        var process = new ProcessBuilder(command).directory(workingDirectory).start();
        var errors = new Thread(() -> drain(process.getErrorStream(), log), "ACP agent stderr");
        errors.setDaemon(true);
        errors.start();
        return new AcpClient(process.getInputStream(), process.getOutputStream(), process, listener, log);
    }

    /** Over existing streams, for an agent started some other way and for tests. */
    public static AcpClient connect(InputStream fromAgent, OutputStream toAgent, AcpListener listener, Consumer<String> log) {
        return new AcpClient(fromAgent, toAgent, null, listener, log);
    }

    private volatile JsonObject agentCapabilities = new JsonObject();

    /** {@code initialize}. The client takes permissions and forms: it neither reads nor writes files nor runs terminals. */
    public CompletableFuture<JsonObject> initialize(String clientName, String clientVersion) {
        var params = new JsonObject();
        params.addProperty("protocolVersion", PROTOCOL_VERSION);
        var info = new JsonObject();
        info.addProperty("name", clientName);
        info.addProperty("version", clientVersion);
        params.add("clientInfo", info);
        var fs = new JsonObject();
        fs.addProperty("readTextFile", false);
        fs.addProperty("writeTextFile", false);
        var capabilities = new JsonObject();
        capabilities.add("fs", fs);
        capabilities.addProperty("terminal", false);
        // Form elicitation: the agent sends ask_user questions as forms this client draws, and any
        // question that a flat form cannot carry stays in the AI Client window.
        var elicitation = new JsonObject();
        elicitation.add("form", new JsonObject());
        capabilities.add("elicitation", elicitation);
        params.add("clientCapabilities", capabilities);
        return connection.request("initialize", params).thenApply(response -> {
            var result = response.getAsJsonObject();
            var version = result.get("protocolVersion");
            if (version == null || !version.isJsonPrimitive() || !version.getAsJsonPrimitive().isNumber()
                    || !Integer.toString(PROTOCOL_VERSION).equals(version.getAsString())) {
                throw new IllegalStateException("Unsupported ACP protocol version: " + version);
            }
            var capabilitiesResult = result.get("agentCapabilities");
            agentCapabilities = capabilitiesResult != null && capabilitiesResult.isJsonObject()
                    ? capabilitiesResult.getAsJsonObject().deepCopy() : new JsonObject();
            return result;
        });
    }

    public boolean supportsEmbeddedContext() {
        return capability("promptCapabilities", "embeddedContext");
    }

    public boolean supportsHttpMcp() {
        return capability("mcpCapabilities", "http");
    }

    private boolean capability(String group, String name) {
        var capabilities = agentCapabilities.get(group);
        if (capabilities == null || !capabilities.isJsonObject()) return false;
        var value = capabilities.getAsJsonObject().get(name);
        return value != null && value.isJsonPrimitive() && value.getAsJsonPrimitive().isBoolean() && value.getAsBoolean();
    }

    /** {@code session/new}; the result carries the session id, and modes and options when the agent has them. */
    public CompletableFuture<JsonObject> newSession(String workingDirectory, JsonArray mcpServers) {
        var params = new JsonObject();
        params.addProperty("cwd", workingDirectory);
        params.add("mcpServers", mcpServers == null ? new JsonArray() : mcpServers);
        return connection.request("session/new", params).thenApply(JsonElement::getAsJsonObject);
    }

    /** AI Client's workspace setup, before the embedded web app opens. */
    public CompletableFuture<JsonObject> openWorkspace(String root, JsonArray mcpServers) {
        var params = new JsonObject();
        params.addProperty("workspaceRoot", root);
        params.add("mcpServers", mcpServers);
        return connection.request("_ai-client/open_workspace", params).thenApply(JsonElement::getAsJsonObject);
    }

    /** {@code session/prompt}; completes with the stop reason once the turn is over. */
    public CompletableFuture<String> prompt(String sessionId, JsonArray content) {
        var params = new JsonObject();
        params.addProperty("sessionId", sessionId);
        params.add("prompt", content);
        return connection.request("session/prompt", params)
                .thenApply(result -> string(result.getAsJsonObject(), "stopReason"));
    }

    /** {@code session/cancel}: the prompt in flight then completes with {@code cancelled}. */
    public void cancel(String sessionId) throws IOException {
        var params = new JsonObject();
        params.addProperty("sessionId", sessionId);
        connection.notify("session/cancel", params);
    }

    /** {@code session/set_mode}; the agent's answer carries no state, the caller keeps it. */
    public CompletableFuture<JsonObject> setMode(String sessionId, String modeId) {
        var params = new JsonObject();
        params.addProperty("sessionId", sessionId);
        params.addProperty("modeId", modeId);
        return connection.request("session/set_mode", params).thenApply(JsonElement::getAsJsonObject);
    }

    /**
     * {@code session/set_config_option}; the answer is the whole configuration again, so the caller takes
     * the new values from it instead of guessing which one changed.
     */
    public CompletableFuture<JsonObject> setConfigOption(String sessionId, String configId, String value) {
        var params = new JsonObject();
        params.addProperty("sessionId", sessionId);
        params.addProperty("configId", configId);
        params.addProperty("value", value);
        return connection.request("session/set_config_option", params).thenApply(JsonElement::getAsJsonObject);
    }

    public boolean isAlive() {
        return process == null || process.isAlive();
    }

    @Override
    public void close() {
        connection.close();
        if (process != null) process.destroy();
    }

    public static JsonObject text(String text) {
        var block = new JsonObject();
        block.addProperty("type", "text");
        block.addProperty("text", text);
        return block;
    }

    public static JsonObject resourceLink(String uri, String name) {
        var block = new JsonObject();
        block.addProperty("type", "resource_link");
        block.addProperty("uri", uri);
        block.addProperty("name", name);
        return block;
    }

    private static CompletableFuture<JsonElement> handle(AcpListener listener, String method, JsonObject params) {
        if ("elicitation/create".equals(method)) {
            return listener.requestElicitation(string(params, "sessionId"), params).thenApply(result -> (JsonElement) result);
        }
        if (!"session/request_permission".equals(method)) {
            return CompletableFuture.failedFuture(new JsonRpcError(JsonRpcError.METHOD_NOT_FOUND, "This client does not take " + method + "."));
        }

        var options = new ArrayList<PermissionOption>();
        if (params.has("options") && params.get("options").isJsonArray()) {
            for (var item : params.getAsJsonArray("options")) {
                var option = item.getAsJsonObject();
                options.add(new PermissionOption(string(option, "optionId"), string(option, "name"), string(option, "kind")));
            }
        }
        var toolCall = params.has("toolCall") && params.get("toolCall").isJsonObject() ? params.getAsJsonObject("toolCall") : new JsonObject();
        return listener.requestPermission(string(params, "sessionId"), toolCall, options).thenApply(chosen -> {
            var outcome = new JsonObject();
            if (chosen == null) {
                outcome.addProperty("outcome", "cancelled");
            } else {
                outcome.addProperty("outcome", "selected");
                outcome.addProperty("optionId", chosen);
            }
            var result = new JsonObject();
            result.add("outcome", outcome);
            return result;
        });
    }

    static String string(JsonObject object, String property) {
        return object != null && object.has(property) && object.get(property).isJsonPrimitive() ? object.get(property).getAsString() : null;
    }

    private static void drain(InputStream stream, Consumer<String> log) {
        try (var reader = new BufferedReader(new InputStreamReader(stream, StandardCharsets.UTF_8))) {
            String line;
            while ((line = reader.readLine()) != null) log.accept(line);
        } catch (IOException error) {
            // The agent is gone; nothing more to read.
        }
    }
}
