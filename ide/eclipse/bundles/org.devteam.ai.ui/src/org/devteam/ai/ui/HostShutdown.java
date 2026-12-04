package org.devteam.ai.ui;

import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.LinkedHashMap;

import org.eclipse.equinox.p2.engine.IProfileRegistry;
import org.eclipse.equinox.p2.query.QueryUtil;
import org.eclipse.equinox.p2.ui.ProvisioningUI;
import org.eclipse.jface.dialogs.IDialogConstants;
import org.eclipse.jface.dialogs.MessageDialog;
import org.eclipse.jface.dialogs.MessageDialogWithToggle;
import org.eclipse.jface.preference.IPersistentPreferenceStore;
import org.eclipse.swt.widgets.Shell;
import org.eclipse.ui.IWorkbench;
import org.osgi.framework.Bundle;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

/** Handles shutdown of the Host belonging to this workspace's data directory. */
final class HostShutdown {

    /** Where the Host publishes its address in the data directory (HostProtocol.AddressFileName). */
    static final String ADDRESS_FILE = "host.json";

    private static final String PRODUCT_NAME = "AI Client";

    private static final int TIMEOUT_MS = 3000;


    private HostShutdown() {
    }

    static String workspaceAddress() {
        try {
            return address(BundledHost.dataDirectory());
        } catch (RuntimeException error) {
            Activator.warn("Could not locate the workspace Host: " + error.getMessage());
            return null;
        }
    }

    static String hostToStopOnExit(IWorkbench workbench, Bundle bundle) {
        var address = workspaceAddress();
        if (address == null || hasPendingUpdate(bundle)) return address;

        var mode = Activator.getDefault().getPreferenceStore().getString(AgentPreferences.HOST_ON_EXIT);
        return switch (mode) {
            case AgentPreferences.STOP -> address;
            case AgentPreferences.KEEP_RUNNING -> null;
            default -> confirmStop(workbench) ? address : null;
        };
    }

    private static boolean hasPendingUpdate(Bundle bundle) {
        try {
            // p2 commits the new profile before requesting a restart. The running bundle still
            // reports its old version, including when the user chooses to restart later.
            var ui = ProvisioningUI.getDefaultUI();
            var registry = ui.getSession().getProvisioningAgent().getService(IProfileRegistry.class);
            if (registry == null || ui.getProfileId() == null) return false;
            var profile = registry.getProfile(ui.getProfileId());
            if (profile == null) return false;

            var units = profile.query(QueryUtil.createIUQuery(bundle.getSymbolicName()), null);
            for (var unit : units) {
                if (!unit.getVersion().toString().equals(bundle.getVersion().toString())) return true;
            }
        } catch (NoClassDefFoundError error) {
            // The workbench can run without p2, for example in a development launch.
        } catch (RuntimeException error) {
            Activator.warn("Could not check for an AI Client plugin update: " + error.getMessage());
        }
        return false;
    }

    private static boolean confirmStop(IWorkbench workbench) {
        var shell = activeShell(workbench);
        if (shell == null || shell.isDisposed()) return false;

        var buttons = new LinkedHashMap<String, Integer>();
        buttons.put("Leave It Running", IDialogConstants.NO_ID);
        buttons.put("Stop the Host", IDialogConstants.YES_ID);
        var dialog = new MessageDialogWithToggle(shell, "AI Client", null,
                "The AI Client Host of this workspace is still running. Stop it when Eclipse exits?"
                        + "\n\nStopping the Host interrupts runs in progress.",
                MessageDialog.QUESTION, buttons, 0,
                "Remember my choice", false);
        var choice = dialog.open();
        var stop = choice == IDialogConstants.YES_ID;
        if ((stop || choice == IDialogConstants.NO_ID) && dialog.getToggleState()) {
            var store = Activator.getDefault().getPreferenceStore();
            store.setValue(AgentPreferences.HOST_ON_EXIT, stop ? AgentPreferences.STOP : AgentPreferences.KEEP_RUNNING);
            if (store instanceof IPersistentPreferenceStore persistentStore) {
                try {
                    persistentStore.save();
                } catch (IOException error) {
                    Activator.warn("Could not save the workspace Host exit preference: " + error.getMessage());
                }
            }
        }
        return stop;
    }

    static void stop(String address) {
        if (address != null && !request(address)) {
            Activator.warn("The AI Client Host at " + address + " did not accept the request to stop.");
        }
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

    private static Shell activeShell(IWorkbench workbench) {
        var display = workbench.getDisplay();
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
