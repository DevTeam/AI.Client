package org.devteam.ai.ui;

import java.io.File;
import java.io.IOException;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.Proxy;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;

import org.devteam.ai.acp.AcpClient;
import org.devteam.ai.acp.AcpListener;
import org.devteam.ai.acp.PermissionOption;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import com.google.gson.JsonParseException;
import com.google.gson.JsonParser;

/** Opens the workspace in the selected Host without starting or prompting a chat session. */
final class WorkspaceHost {
    private static final AcpListener NO_SESSION = new AcpListener() {
        @Override
        public void update(String sessionId, JsonObject update) {
        }

        @Override
        public CompletableFuture<String> requestPermission(String sessionId, JsonObject toolCall, List<PermissionOption> options) {
            return CompletableFuture.completedFuture(null);
        }
    };

    private WorkspaceHost() {
    }

    static URI open(String workspaceRoot, JsonArray servers, boolean workspaceData)
            throws IOException, ExecutionException, InterruptedException, TimeoutException {
        try (var client = AcpClient.start(BundledHost.command(workspaceData), new File(workspaceRoot),
                NO_SESSION, ignored -> { })) {
            client.initialize("eclipse-ai-client", "0.1.0").get(40, TimeUnit.SECONDS);
            var result = client.openWorkspace(workspaceRoot, servers).get(30, TimeUnit.SECONDS);
            var url = URI.create(result.get("url").getAsString());
            if (!isLocalHttp(url)) throw new IOException("The AI Client Host returned a non-local web address.");

            var connection = connect(url.resolve("/_framework/blazor.webassembly.js"), 5000);
            try {
                if (connection.getResponseCode() != HttpURLConnection.HTTP_OK)
                    throw new IOException("The Host does not serve AI.Web. Start it with --serve-web.");
            } finally {
                connection.disconnect();
            }
            var projectId = UUID.fromString(result.get("projectId").getAsString());
            return url.resolve("/?mainProjectId=" + projectId + "&project=" + projectId);
        }
    }

    static boolean isHealthy(URI url) {
        try {
            var connection = connect(url.resolve("/api/health"), 2000);
            try {
                if (connection.getResponseCode() != HttpURLConnection.HTTP_OK) return false;
                try (var body = new InputStreamReader(connection.getInputStream(), StandardCharsets.UTF_8)) {
                    var health = JsonParser.parseReader(body);
                    if (!health.isJsonObject()) return false;
                    var product = health.getAsJsonObject().get("productName");
                    return product != null && product.isJsonPrimitive() && "AI Client".equals(product.getAsString());
                }
            } finally {
                connection.disconnect();
            }
        } catch (IOException | JsonParseException error) {
            return false;
        }
    }

    /** Keeps the selected project, chat and branch if the replacement opens the same workspace project. */
    static URI restoreLocation(URI workspace, URI previous) {
        if (previous == null || !"/".equals(previous.getPath()) || previous.getRawQuery() == null) return workspace;
        var mainProject = workspace.getRawQuery().split("&", 2)[0];
        var previousQuery = previous.getRawQuery();
        return Arrays.asList(previousQuery.split("&")).contains(mainProject)
                ? workspace.resolve("/?" + previousQuery)
                : workspace;
    }

    static boolean sameOrigin(URI first, URI second) {
        return first.getScheme().equalsIgnoreCase(second.getScheme())
                && first.getAuthority().equalsIgnoreCase(second.getAuthority());
    }

    private static HttpURLConnection connect(URI url, int timeout) throws IOException {
        var connection = (HttpURLConnection) url.toURL().openConnection(Proxy.NO_PROXY);
        connection.setInstanceFollowRedirects(false);
        connection.setConnectTimeout(timeout);
        connection.setReadTimeout(timeout);
        return connection;
    }

    private static boolean isLocalHttp(URI url) {
        var host = url.getHost();
        return url.getUserInfo() == null && "http".equalsIgnoreCase(url.getScheme()) && host != null
                && ("127.0.0.1".equals(host) || "[::1]".equals(host) || "localhost".equalsIgnoreCase(host));
    }
}
