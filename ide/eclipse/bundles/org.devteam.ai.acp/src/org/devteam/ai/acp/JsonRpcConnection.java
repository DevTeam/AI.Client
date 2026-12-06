package org.devteam.ai.acp;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.io.Writer;
import java.io.OutputStreamWriter;
import java.nio.charset.StandardCharsets;
import java.util.Map;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.Consumer;

import com.google.gson.JsonElement;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.google.gson.JsonSyntaxException;

/**
 * JSON-RPC 2.0 over a pair of streams, one message per line, as the ACP stdio transport defines it.
 * A reader thread takes the other side's messages: responses complete the futures of {@link #request},
 * requests go to the {@link RequestHandler} and notifications to the {@link NotificationHandler}.
 */
public final class JsonRpcConnection implements AutoCloseable {

    /** Answers a request from the other side; the future may complete later, for example after a person decides. */
    @FunctionalInterface
    public interface RequestHandler {
        CompletableFuture<JsonElement> handle(String method, JsonObject params);
    }

    @FunctionalInterface
    public interface NotificationHandler {
        void handle(String method, JsonObject params);
    }

    private final InputStream inputStream;
    private final BufferedReader input;
    private final Writer output;
    private final RequestHandler requests;
    private final NotificationHandler notifications;
    private final Consumer<String> log;
    private final Map<Long, CompletableFuture<JsonElement>> pending = new ConcurrentHashMap<>();
    private final AtomicLong nextId = new AtomicLong();
    private final CompletableFuture<Void> closed = new CompletableFuture<>();
    /** How many requests of the other side are being answered right now, and the lock that guards it. */
    private final Object answers = new Object();
    private int answersInFlight;
    private Thread reader;

    public JsonRpcConnection(InputStream input, OutputStream output, RequestHandler requests,
            NotificationHandler notifications, Consumer<String> log) {
        this.inputStream = input;
        this.input = new BufferedReader(new InputStreamReader(input, StandardCharsets.UTF_8));
        this.output = new OutputStreamWriter(output, StandardCharsets.UTF_8);
        this.requests = requests;
        this.notifications = notifications;
        this.log = log;
    }

    /** Starts reading. The returned future completes when the other side closes its output or the connection is closed. */
    public CompletableFuture<Void> start() {
        reader = new Thread(this::read, "ACP connection reader");
        reader.setDaemon(true);
        reader.start();
        return closed;
    }

    public CompletableFuture<JsonElement> request(String method, JsonObject params) {
        var id = nextId.incrementAndGet();
        var answer = new CompletableFuture<JsonElement>();
        pending.put(id, answer);
        var message = new JsonObject();
        message.addProperty("jsonrpc", "2.0");
        message.addProperty("id", id);
        message.addProperty("method", method);
        message.add("params", params);
        try {
            write(message);
        } catch (IOException error) {
            pending.remove(id);
            answer.completeExceptionally(error);
        }
        return answer;
    }

    public void notify(String method, JsonObject params) throws IOException {
        var message = new JsonObject();
        message.addProperty("jsonrpc", "2.0");
        message.addProperty("method", method);
        message.add("params", params);
        write(message);
    }

    @Override
    public void close() {
        // The reader thread holds the buffered reader's lock while it waits inside read(), so closing
        // through that reader would wait for the next message that never comes. The raw stream is
        // closed instead: it releases the pending read, and the reader then ends by itself.
        finish();
        // An answer the other side is still owed is written before the output goes away: a request
        // completed from another thread may reach its response only after this close has begun.
        awaitAnswers();
        synchronized (output) {
            try {
                output.close();
            } catch (IOException error) {
                log.accept("ACP: closing the output failed: " + error.getMessage());
            }
        }
        try {
            inputStream.close();
        } catch (IOException error) {
            log.accept("ACP: closing the input failed: " + error.getMessage());
        }
        if (reader != null) reader.interrupt();
    }

    /** Waits a moment for the answers in flight to be written; a request nobody answered does not block it for long. */
    private void awaitAnswers() {
        var deadline = System.nanoTime() + java.util.concurrent.TimeUnit.SECONDS.toNanos(2);
        synchronized (answers) {
            while (answersInFlight > 0) {
                var left = deadline - System.nanoTime();
                if (left <= 0) return;
                try {
                    answers.wait(Math.max(1, java.util.concurrent.TimeUnit.NANOSECONDS.toMillis(left)));
                } catch (InterruptedException error) {
                    Thread.currentThread().interrupt();
                    return;
                }
            }
        }
    }

    private void beginAnswer() {
        synchronized (answers) {
            answersInFlight++;
        }
    }

    private void endAnswer() {
        synchronized (answers) {
            answersInFlight--;
            answers.notifyAll();
        }
    }

    private void read() {
        try {
            String line;
            while ((line = input.readLine()) != null) {
                if (!line.isBlank()) dispatch(line);
            }
        } catch (IOException error) {
            if (!closed.isDone()) log.accept("ACP: reading failed: " + error.getMessage());
        } finally {
            finish();
        }
    }

    private void finish() {
        // Nothing answers an open request once the other side is gone.
        pending.values().forEach(answer -> answer.completeExceptionally(new IOException("The agent closed the connection.")));
        pending.clear();
        closed.complete(null);
    }

    private void dispatch(String line) {
        JsonObject message;
        try {
            message = JsonParser.parseString(line).getAsJsonObject();
        } catch (JsonSyntaxException | IllegalStateException error) {
            log.accept("ACP: the agent sent something that is not a JSON object: " + abbreviate(line));
            return;
        }

        var id = message.get("id");
        var method = message.has("method") ? message.get("method").getAsString() : null;
        var params = message.has("params") && message.get("params").isJsonObject() ? message.getAsJsonObject("params") : new JsonObject();
        if (method == null) {
            complete(id, message);
        } else if (id == null || id.isJsonNull()) {
            try {
                notifications.handle(method, params);
            } catch (RuntimeException error) {
                log.accept("ACP: handling " + method + " failed: " + error);
            }
        } else {
            answer(id, method, params);
        }
    }

    private void complete(JsonElement id, JsonObject message) {
        if (id == null || !id.isJsonPrimitive() || !id.getAsJsonPrimitive().isNumber()) return;
        var answer = pending.remove(id.getAsLong());
        if (answer == null) return;
        if (message.has("error") && message.get("error").isJsonObject()) {
            var error = message.getAsJsonObject("error");
            answer.completeExceptionally(new JsonRpcError(
                    error.has("code") ? error.get("code").getAsInt() : JsonRpcError.INTERNAL_ERROR,
                    error.has("message") ? error.get("message").getAsString() : "The agent answered with an error."));
        } else {
            answer.complete(message.has("result") ? message.get("result") : JsonNull.INSTANCE);
        }
    }

    private void answer(JsonElement id, String method, JsonObject params) {
        // Counted before the handler runs: a person may answer the request from another thread, and
        // that answer must still reach the other side even if this connection is being closed now.
        beginAnswer();
        CompletableFuture<JsonElement> result;
        try {
            result = requests.handle(method, params);
        } catch (RuntimeException error) {
            result = CompletableFuture.failedFuture(error);
        }

        result.whenComplete((value, error) -> {
            var response = new JsonObject();
            response.addProperty("jsonrpc", "2.0");
            response.add("id", id);
            if (error == null) {
                response.add("result", value == null ? new JsonObject() : value);
            } else {
                var cause = error.getCause() != null && error instanceof java.util.concurrent.CompletionException ? error.getCause() : error;
                var body = new JsonObject();
                body.addProperty("code", cause instanceof JsonRpcError rpc ? rpc.code() : JsonRpcError.INTERNAL_ERROR);
                body.addProperty("message", String.valueOf(cause.getMessage()));
                response.add("error", body);
            }
            try {
                write(response);
            } catch (IOException writeError) {
                log.accept("ACP: answering " + method + " failed: " + writeError.getMessage());
            } finally {
                endAnswer();
            }
        });
    }

    private void write(JsonObject message) throws IOException {
        // Gson's compact form has no line breaks: those inside strings are escaped.
        var line = message.toString() + "\n";
        synchronized (output) {
            output.write(line);
            output.flush();
        }
    }

    private static String abbreviate(String text) {
        return text.length() <= 200 ? text : text.substring(0, 200) + "…";
    }
}
