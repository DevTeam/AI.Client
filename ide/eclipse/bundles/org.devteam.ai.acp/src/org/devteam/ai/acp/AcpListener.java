package org.devteam.ai.acp;

import java.util.List;
import java.util.concurrent.CompletableFuture;

import com.google.gson.JsonObject;

/** What an agent tells the client and asks of it. Called on the connection's reader thread. */
public interface AcpListener {

    /** A {@code session/update}: answer chunks, tool calls, plans, commands and so on. */
    void update(String sessionId, JsonObject update);

    /**
     * A {@code session/request_permission}. The future completes with the chosen option's id, or with
     * null when the person dismissed the request or the turn was cancelled.
     */
    CompletableFuture<String> requestPermission(String sessionId, JsonObject toolCall, List<PermissionOption> options);

    /** The agent process ended or closed its output. */
    default void closed() {
    }
}
