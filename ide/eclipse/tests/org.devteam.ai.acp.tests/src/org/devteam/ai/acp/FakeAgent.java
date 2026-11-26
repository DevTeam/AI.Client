package org.devteam.ai.acp;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.PipedInputStream;
import java.io.PipedOutputStream;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

/** The agent's end of a pair of pipes: a test reads what the client sent and writes what the agent says. */
final class FakeAgent implements AutoCloseable {
    final PipedInputStream toClient = new PipedInputStream(1 << 16);
    final PipedOutputStream fromClient = new PipedOutputStream();
    private final Writer writer;
    private final BlockingQueue<JsonObject> received = new LinkedBlockingQueue<>();

    FakeAgent() throws IOException {
        var agentOut = new PipedOutputStream(toClient);
        writer = new OutputStreamWriter(agentOut, StandardCharsets.UTF_8);
        var agentIn = new PipedInputStream(fromClient, 1 << 16);
        var reader = new Thread(() -> {
            try (var lines = new BufferedReader(new InputStreamReader(agentIn, StandardCharsets.UTF_8))) {
                String line;
                while ((line = lines.readLine()) != null) received.add(JsonParser.parseString(line).getAsJsonObject());
            } catch (IOException error) {
                // The client closed its end.
            }
        }, "fake agent");
        reader.setDaemon(true);
        reader.start();
    }

    /** The next message the client sent; fails after five seconds. */
    JsonObject next() throws InterruptedException {
        var message = received.poll(5, TimeUnit.SECONDS);
        if (message == null) throw new AssertionError("The client sent nothing.");
        return message;
    }

    void send(String json) throws IOException {
        writer.write(JsonParser.parseString(json).toString() + "\n");
        writer.flush();
    }

    void answer(JsonObject request, String resultJson) throws IOException {
        send("{\"jsonrpc\":\"2.0\",\"id\":" + request.get("id") + ",\"result\":" + resultJson + "}");
    }

    @Override
    public void close() throws IOException {
        writer.close();
    }
}
