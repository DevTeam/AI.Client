package org.devteam.ai.acp;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;
import java.util.List;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;

import org.junit.jupiter.api.Test;

import com.google.gson.JsonObject;

/**
 * The client's side of {@code ask_user}: it announces form elicitation, routes a form to the listener
 * and sends the person's answer back in the shape the agent reads.
 */
class AcpElicitationTest {

    /** Records what the client was asked and answers with a fixed result. */
    private static final class Forms implements AcpListener {
        volatile JsonObject asked;
        volatile String session;
        private final JsonObject answer;

        Forms(JsonObject answer) {
            this.answer = answer;
        }

        @Override
        public void update(String sessionId, JsonObject update) {
        }

        @Override
        public CompletableFuture<String> requestPermission(String sessionId, JsonObject toolCall, List<PermissionOption> options) {
            return CompletableFuture.completedFuture(null);
        }

        @Override
        public CompletableFuture<JsonObject> requestElicitation(String sessionId, JsonObject request) {
            this.session = sessionId;
            this.asked = request;
            return CompletableFuture.completedFuture(answer);
        }
    }

    @Test
    void announcesFormElicitationAndRoutesAFormToTheListener() throws Exception {
        try (var agent = new FakeAgent()) {
            var accepted = new JsonObject();
            accepted.addProperty("action", "accept");
            var content = new JsonObject();
            content.addProperty("q1", "Blue");
            accepted.add("content", content);
            var forms = new Forms(accepted);
            var client = AcpClient.connect(agent.toClient, agent.fromClient, forms, line -> { });

            client.initialize("test", "1");
            var initialize = agent.next();
            var capabilities = initialize.getAsJsonObject("params").getAsJsonObject("clientCapabilities");
            assertTrue(capabilities.has("elicitation"), capabilities.toString());
            assertTrue(capabilities.getAsJsonObject("elicitation").has("form"), capabilities.toString());
            assertEquals(1, initialize.getAsJsonObject("params").get("protocolVersion").getAsInt());
            agent.answer(initialize, "{\"protocolVersion\":1,\"agentCapabilities\":{}}");

            agent.send("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"elicitation/create\",\"params\":{\"sessionId\":\"s1\","
                    + "\"mode\":\"form\",\"message\":\"Which colour?\",\"requestedSchema\":{\"type\":\"object\","
                    + "\"properties\":{\"q1\":{\"type\":\"string\",\"title\":\"Colour\",\"enum\":[\"Blue\",\"Red\"]}}}}}");

            var answer = agent.next();
            assertEquals(5, answer.get("id").getAsInt(), answer.toString());
            var result = answer.getAsJsonObject("result");
            assertEquals("accept", result.get("action").getAsString());
            assertEquals("Blue", result.getAsJsonObject("content").get("q1").getAsString());
            assertEquals("s1", forms.session);
            assertEquals("Which colour?", forms.asked.get("message").getAsString());
            client.close();
        }
    }

    @Test
    void aListenerWithoutFormsDeclinesSoTheTurnDoesNotWait() throws Exception {
        try (var agent = new FakeAgent()) {
            // The default requestElicitation declines at once: this client draws no forms, and the
            // agent must learn that instead of hanging on an answer nobody will give.
            var listener = new AcpListener() {
                @Override
                public void update(String sessionId, JsonObject update) {
                }

                @Override
                public CompletableFuture<String> requestPermission(String sessionId, JsonObject toolCall, List<PermissionOption> options) {
                    return CompletableFuture.completedFuture(null);
                }
            };
            var client = AcpClient.connect(agent.toClient, agent.fromClient, listener, line -> { });

            agent.send("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"elicitation/create\",\"params\":{\"sessionId\":\"s1\","
                    + "\"mode\":\"form\",\"message\":\"Which colour?\",\"requestedSchema\":{\"type\":\"object\",\"properties\":{}}}}");

            var answer = agent.next();
            assertEquals(9, answer.get("id").getAsInt(), answer.toString());
            assertEquals("decline", answer.getAsJsonObject("result").get("action").getAsString());
            assertFalse(answer.getAsJsonObject("result").has("content"), answer.toString());
            client.close();
        }
    }
}
