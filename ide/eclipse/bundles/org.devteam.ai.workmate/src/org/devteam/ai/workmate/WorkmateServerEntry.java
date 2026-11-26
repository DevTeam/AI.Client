package org.devteam.ai.workmate;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;

/**
 * Workmate's MCP server as an entry of {@code session/new.mcpServers}: an HTTP server on loopback with the
 * token in an {@code Authorization: Bearer} header.
 *
 * <p>What it produces is an ACP payload and nothing more, so this bundle needs no part of the ACP client
 * and can be tested on its own. A server that cannot be used produces no entry rather than an entry the
 * agent would fail on at its first tool call.
 */
public final class WorkmateServerEntry {

    private WorkmateServerEntry() {
    }

    /** The entry for the server the workbench has, or null when there is no usable server. */
    public static JsonObject current() {
        return of(WorkmateServer.read());
    }

    /**
     * Why the server is not offered, for the view; null when it is. A wrong state is a reason to say so in
     * the chat rather than to leave the person wondering where their 1C:EDT tools went.
     */
    public static String problem() {
        return WorkmateServer.read().problem();
    }

    /** The entry for one server, or null when it cannot be used: an entry the agent would fail on is worse. */
    static JsonObject of(WorkmateServer server) {
        return server.problem() == null ? entry(server) : null;
    }

    /** The entry for one server, whatever its state: what the caller decided to offer. */
    static JsonObject entry(WorkmateServer server) {        var entry = new JsonObject();
        entry.addProperty("name", WorkmateServer.NAME);
        entry.addProperty("type", "http");
        entry.addProperty("url", server.url());
        var headers = new JsonArray();
        var authorization = new JsonObject();
        authorization.addProperty("name", "Authorization");
        // Only a bearer token is taken: the agent keeps it in its own credential store and does not show it.
        authorization.addProperty("value", "Bearer " + server.token());
        headers.add(authorization);
        entry.add("headers", headers);
        return entry;
    }
}
