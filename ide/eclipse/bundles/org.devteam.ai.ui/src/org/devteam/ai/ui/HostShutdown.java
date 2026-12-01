package org.devteam.ai.ui;

import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.concurrent.atomic.AtomicBoolean;

import org.eclipse.jface.dialogs.MessageDialog;
import org.eclipse.swt.widgets.Display;
import org.eclipse.swt.widgets.Shell;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

/**
 * Stops the Host this plugin started, so that an upgrade of the plugin does not leave the workbench
 * on the previous build's UI.
 *
 * <p>A Host outlives the workbench by design: a run keeps going while Eclipse is closed, and the
 * view finds the same Host again when it reopens. That is why nothing stops it on its own, and why
 * the address file left behind is reused by a later build unless something closes it. The Host of
 * another build speaks the same API, so nothing but the ask tells it apart
 * (docs/42-ide-integration-acp.md).
 *
 * <p>Only the Host whose data directory is this workspace's store is touched, and only after the
 * person agreed: a run in it ends. A shared Host — the one the desktop app and the browser client
 * use, or the one a person installed — is not this plugin's and is never asked.
 */
final class HostShutdown {

    /** Where the Host publishes its address in the data directory (HostProtocol.AddressFileName). */
    static final String ADDRESS_FILE = "host.json";

    private static final String PRODUCT_NAME = "AI Client";

    private static final int TIMEOUT_MS = 3000;

    private static final AtomicBoolean asked = new AtomicBoolean();

    private HostShutdown() {
    }

    /**
     * Offers to stop the workspace Host once per workbench run. A declined or dismissed question
     * leaves it running, and nothing asks again.
     */
    static void offerStopOnExit() {
        if (!asked.compareAndSet(false, true)) return;
        try {
            offer();
        } catch (RuntimeException | UnsatisfiedLinkError error) {
            // The workbench is tearing its display down; nothing here is worth a failed exit.
            Activator.warn("Could not offer to stop the AI Client Host: " + error.getMessage());
        }
    }

    private static void offer() {
        if (!AgentPreferences.usesHostAgent() || !AgentPreferences.usesWorkspaceData()) return;
        if (Activator.getDefault() == null) return;
        var address = address(BundledHost.dataDirectory());
        if (address == null) return;

        var display = Display.getDefault();
        if (display == null || display.isDisposed()) return;
        var confirm = new Runnable() {
            @Override
            public void run() {
                var shell = activeShell(display);
                if (shell == null || shell.isDisposed()) return;
                var stop = new MessageDialog(shell, "AI Client", null,
                        "The AI Client Host of this workspace is still running. Stop it, so that the next "
                                + "start uses the build installed now?\n\nA run still in progress in it ends.",
                        MessageDialog.QUESTION, new String[] {"Leave It Running", "Stop the Host"}, 0);
                if (stop.open() != 1) return;
                if (!request(address)) {
                    MessageDialog.openWarning(shell, "AI Client",
                            "The AI Client Host at " + address + " did not accept the request to stop.");
                }
            }
        };
        if (Display.getCurrent() != null) confirm.run();
        else display.syncExec(confirm);
    }

    /**
     * The address the Host of {@code dataDirectory} published, or null when it published none. The
     * file survives a crash, so the caller treats it as a hint rather than proof.
     */
    static String address(String dataDirectory) {
        var file = Path.of(dataDirectory, ADDRESS_FILE);
        try {
            if (!Files.isRegularFile(file)) return null;
            var parsed = JsonParser.parseString(Files.readString(file, StandardCharsets.UTF_8));
            if (!parsed.isJsonObject()) return null;
            var published = parsed.getAsJsonObject();
            if (!PRODUCT_NAME.equals(string(published, "productName"))) return null;
            var address = string(published, "address");
            var uri = address == null ? null : URI.create(address);
            if (uri == null || !"http".equalsIgnoreCase(uri.getScheme()) || !isLoopback(uri.getHost())) return null;
            return address;
        } catch (IOException | IllegalArgumentException error) {
            // Unreadable or being replaced: there is nothing to stop.
            return null;
        }
    }

    /** Asks the Host at {@code address} to shut down; true when it accepted the request. */
    static boolean request(String address) {
        HttpURLConnection connection = null;
        try {
            var url = URI.create(address).resolve("/api/host/stop").toURL();
            connection = (HttpURLConnection) url.openConnection();
            connection.setRequestMethod("POST");
            connection.setConnectTimeout(TIMEOUT_MS);
            connection.setReadTimeout(TIMEOUT_MS);
            connection.setDoOutput(true);
            connection.setFixedLengthStreamingMode(0);
            connection.getOutputStream().close();
            return connection.getResponseCode() == HttpURLConnection.HTTP_ACCEPTED;
        } catch (IOException | IllegalArgumentException error) {
            return false;
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private static boolean isLoopback(String host) {
        return "127.0.0.1".equals(host) || "localhost".equalsIgnoreCase(host) || "[::1]".equals(host) || "::1".equals(host);
    }

    private static Shell activeShell(Display display) {
        var shell = display.getActiveShell();
        if (shell != null && !shell.isDisposed()) return shell;
        var shells = display.getShells();
        return shells.length == 0 ? null : shells[0];
    }

    private static String string(JsonObject json, String property) {
        return json.has(property) && json.get(property).isJsonPrimitive()
                ? json.get(property).getAsString()
                : null;
    }
}
