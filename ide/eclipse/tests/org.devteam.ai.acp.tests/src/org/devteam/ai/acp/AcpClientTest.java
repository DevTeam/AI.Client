package org.devteam.ai.acp;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertInstanceOf;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;

import org.junit.jupiter.api.Test;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;

class AcpClientTest {

    /** Records what the agent says and answers permission requests with a fixed option. */
    private static final class Recorder implements AcpListener {
        final List<JsonObject> updates = Collections.synchronizedList(new ArrayList<>());
        final List<List<PermissionOption>> asked = Collections.synchronizedList(new ArrayList<>());
        final CompletableFuture<Void> closed = new CompletableFuture<>();
        String answer = "allow";

        @Override
        public void update(String sessionId, JsonObject update) {
            updates.add(update);
        }

        @Override
        public CompletableFuture<String> requestPermission(String sessionId, JsonObject toolCall, List<PermissionOption> options) {
            asked.add(options);
            return CompletableFuture.completedFuture(answer);
        }

        @Override
        public void closed() {
            closed.complete(null);
        }
    }

    @Test
    void initializesStartsASessionAndRunsATurn() throws Exception {
        try (var agent = new FakeAgent()) {
            var recorder = new Recorder();
            var client = AcpClient.connect(agent.toClient, agent.fromClient, recorder, line -> { });

            var initialized = client.initialize("test", "1");
            var initialize = agent.next();
            assertEquals("initialize", initialize.get("method").getAsString());
            assertEquals(1, initialize.getAsJsonObject("params").get("protocolVersion").getAsInt());
            agent.answer(initialize, "{\"protocolVersion\":1,\"agentCapabilities\":{\"loadSession\":true}}");
            assertTrue(initialized.get(5, TimeUnit.SECONDS).getAsJsonObject("agentCapabilities").get("loadSession").getAsBoolean());

            var session = client.newSession("C:\\work", new JsonArray());
            var newSession = agent.next();
            assertEquals("C:\\work", newSession.getAsJsonObject("params").get("cwd").getAsString());
            agent.answer(newSession, "{\"sessionId\":\"s1\"}");
            assertEquals("s1", session.get(5, TimeUnit.SECONDS).get("sessionId").getAsString());

            var content = new JsonArray();
            content.add(AcpClient.text("Hello"));
            var turn = client.prompt("s1", content);
            var prompt = agent.next();
            assertEquals("Hello", prompt.getAsJsonObject("params").getAsJsonArray("prompt").get(0).getAsJsonObject().get("text").getAsString());
            agent.send("{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"s1\","
                    + "\"update\":{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"Hi\"}}}}");
            agent.send("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"session/request_permission\",\"params\":{\"sessionId\":\"s1\","
                    + "\"toolCall\":{\"toolCallId\":\"c1\",\"title\":\"Write file\"},"
                    + "\"options\":[{\"optionId\":\"allow\",\"name\":\"Allow\",\"kind\":\"allow_once\"},{\"optionId\":\"deny\",\"name\":\"Deny\",\"kind\":\"reject_once\"}]}}");

            var permission = agent.next();
            assertEquals(7, permission.get("id").getAsInt());
            var outcome = permission.getAsJsonObject("result").getAsJsonObject("outcome");
            assertEquals("selected", outcome.get("outcome").getAsString());
            assertEquals("allow", outcome.get("optionId").getAsString());
            assertEquals(2, recorder.asked.get(0).size());
            assertTrue(recorder.asked.get(0).get(0).allows());
            assertFalse(recorder.asked.get(0).get(1).allows());

            agent.answer(prompt, "{\"stopReason\":\"end_turn\"}");
            assertEquals("end_turn", turn.get(5, TimeUnit.SECONDS));
            assertEquals("Hi", recorder.updates.get(0).getAsJsonObject("content").get("text").getAsString());
            client.close();
        }
    }

    @Test
    void reportsADismissedPermissionAsCancelled() throws Exception {
        try (var agent = new FakeAgent()) {
            var recorder = new Recorder();
            recorder.answer = null;
            var client = AcpClient.connect(agent.toClient, agent.fromClient, recorder, line -> { });

            agent.send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"session/request_permission\",\"params\":{\"sessionId\":\"s1\",\"options\":[]}}");

            assertEquals("cancelled", agent.next().getAsJsonObject("result").getAsJsonObject("outcome").get("outcome").getAsString());
            client.close();
        }
    }

    @Test
    void refusesRequestsItDoesNotTake() throws Exception {
        try (var agent = new FakeAgent()) {
            var client = AcpClient.connect(agent.toClient, agent.fromClient, new Recorder(), line -> { });

            agent.send("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"fs/read_text_file\",\"params\":{}}");

            assertEquals(JsonRpcError.METHOD_NOT_FOUND, agent.next().getAsJsonObject("error").get("code").getAsInt());
            client.close();
        }
    }

    @Test
    void failsTheRequestsInFlightWhenTheAgentGoesAway() throws Exception {
        var agent = new FakeAgent();
        var recorder = new Recorder();
        var client = AcpClient.connect(agent.toClient, agent.fromClient, recorder, line -> { });
        var initialized = client.initialize("test", "1");
        agent.next();

        agent.close();

        var error = assertThrows(ExecutionException.class, () -> initialized.get(5, TimeUnit.SECONDS));
        assertInstanceOf(java.io.IOException.class, error.getCause());
        recorder.closed.get(5, TimeUnit.SECONDS);
        client.close();
    }

    @Test
    void passesTheAgentsErrorOn() throws Exception {
        try (var agent = new FakeAgent()) {
            var client = AcpClient.connect(agent.toClient, agent.fromClient, new Recorder(), line -> { });
            var session = client.newSession("relative", new JsonArray());
            var request = agent.next();

            agent.send("{\"jsonrpc\":\"2.0\",\"id\":" + request.get("id") + ",\"error\":{\"code\":-32602,\"message\":\"cwd must be an absolute path.\"}}");

            var error = assertThrows(ExecutionException.class, () -> session.get(5, TimeUnit.SECONDS));
            var rpc = assertInstanceOf(JsonRpcError.class, error.getCause());
            assertEquals(JsonRpcError.INVALID_PARAMS, rpc.code());
            assertEquals("cwd must be an absolute path.", rpc.getMessage());
            client.close();
        }
    }
}
