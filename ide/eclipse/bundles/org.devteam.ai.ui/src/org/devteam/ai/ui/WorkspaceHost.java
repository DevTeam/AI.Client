package org.devteam.ai.ui;

import java.io.File;
import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URI;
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

/** Opens the workspace in the shared Host without starting or prompting a chat session. */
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

    static URI open(String workspaceRoot, JsonArray servers)
            throws IOException, ExecutionException, InterruptedException, TimeoutException {
        try (var client = AcpClient.start(BundledHost.command(), new File(workspaceRoot), NO_SESSION, ignored -> { })) {
            client.initialize("eclipse-ai-client", "0.1.0").get(40, TimeUnit.SECONDS);
            var result = client.openWorkspace(workspaceRoot, servers).get(30, TimeUnit.SECONDS);
            var url = URI.create(result.get("url").getAsString());
            if (!isLocalHttp(url)) throw new IOException("The AI Client Host returned a non-local web address.");

            var connection = (HttpURLConnection) url.resolve("/_framework/blazor.webassembly.js").toURL().openConnection();
            connection.setInstanceFollowRedirects(false);
            connection.setConnectTimeout(5000);
            connection.setReadTimeout(5000);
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

    private static boolean isLocalHttp(URI url) {
        var host = url.getHost();
        return url.getUserInfo() == null && "http".equalsIgnoreCase(url.getScheme()) && host != null
                && ("127.0.0.1".equals(host) || "[::1]".equals(host) || "localhost".equalsIgnoreCase(host));
    }
}
