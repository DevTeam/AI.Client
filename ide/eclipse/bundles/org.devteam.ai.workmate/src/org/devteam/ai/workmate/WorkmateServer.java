package org.devteam.ai.workmate;

import java.util.Optional;

import org.eclipse.core.runtime.Platform;
import org.eclipse.core.runtime.preferences.IEclipsePreferences;
import org.eclipse.core.runtime.preferences.InstanceScope;
import org.eclipse.equinox.security.storage.ISecurePreferences;
import org.eclipse.equinox.security.storage.SecurePreferencesFactory;

/**
 * The Workmate plugin's own MCP server, as the person configured it there.
 *
 * <p>The keys belong to another product, which this plugin does not depend on: they are read by node and
 * key and every read is defensive. A node that is not there, a value of the wrong type, a server that was
 * never given a token — each of those means "no server", never an exception in the middle of a chat.
 *
 * <p>Where the values come from is {@link Settings} and {@link Tokens}, so the rules here — which
 * combinations make a usable server, what a missing value falls back to — are tested without a workbench,
 * and the Eclipse stores appear only in {@link #read()}.
 */
public final class WorkmateServer {

    /** The node Workmate keeps its MCP server settings in. */
    static final String PREFERENCES_NODE = "com.e1c.edt.ai.mcp.ui";

    /** The secure node and key of the token the server checks. */
    static final String SECURE_NODE = "/com/e1c/edt/ai/mcp";
    static final String SECURE_TOKEN_KEY = "token";

    static final String ENABLED = "mcpServerEnabled";
    static final String PORT = "mcpServerPort";

    /** The port Workmate uses when the setting is absent, which is the one its own dialog offers. */
    static final int DEFAULT_PORT = 7425;

    /** What the server is called in the chat and to the Host; a short name, because it is a tool prefix. */
    public static final String NAME = "edt";

    /** Workmate's preference values, as this plugin needs to read them. */
    interface Settings {
        boolean isEnabled();

        /** The configured port, or null when the setting is not there. */
        Integer port();
    }

    /** The token Workmate's server checks, or null when it has none. */
    interface Tokens {
        String token();
    }

    private final boolean installed;
    private final boolean enabled;
    private final int port;
    private final String token;

    private WorkmateServer(boolean installed, boolean enabled, int port, String token) {
        this.installed = installed;
        this.enabled = enabled;
        this.port = port;
        this.token = token;
    }

    /**
     * What the workbench has now. Workmate is disabled unless it was switched on, which is its own default:
     * a server that is off is not started, and passing its address would only fail at the first tool call.
     */
    public static WorkmateServer read() {
        return read(isInstalled(), preferences(), secureStore());
    }

    /**
     * What the named stores say, which is how the tests reach every combination. A null preferences node is
     * a Workmate that keeps no settings, and a null store one whose password was never given.
     */
    static WorkmateServer read(boolean installed, Settings settings, Tokens tokens) {
        return new WorkmateServer(installed, switchedOn(settings), port(settings), token(tokens));
    }

    private static WorkmateServer read(boolean installed, IEclipsePreferences preferences, ISecurePreferences secure) {
        return read(installed, preferences(preferences), secure(secure));
    }

    /** Whether the plugin is installed at all, so the view can tell "off" from "not there". */
    public static boolean isInstalled() {
        // Asking the platform for the bundle does not start it, and answers false on a workbench where
        // Workmate was never installed, which is the ordinary case for this plugin.
        try {
            return Platform.getBundle(PREFERENCES_NODE) != null;
        } catch (RuntimeException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "The workbench could not say whether Workmate is installed.", error);
            return false;
        }
    }

    /** Whether Workmate's server is switched on. */
    public boolean isEnabled() {
        return enabled;
    }

    /** The address the server listens on: loopback only, because the token is the only thing guarding it. */
    public String url() {
        return "http://127.0.0.1:" + port + "/mcp";
    }

    /** The bearer token, or null when Workmate has none, which means there is no server to call. */
    public String token() {
        return token;
    }

    /** Why the server cannot be offered, or null when it can. */
    public String problem() {
        if (!installed) return "Workmate is not installed, so its 1C:EDT tools are not available.";
        if (!enabled) return "Workmate's MCP server is switched off, so its 1C:EDT tools are not available.";
        if (token == null || token.isBlank()) return "Workmate's MCP server has no token, so it cannot be called.";
        return null;
    }

    private static boolean switchedOn(Settings settings) {
        if (settings == null) return false;
        try {
            return settings.isEnabled();
        } catch (RuntimeException | LinkageError error) {
            // A malformed value is not a reason to fail the chat: the server is simply not offered.
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "Workmate's MCP server setting could not be read.", error);
            return false;
        }
    }

    private static int port(Settings settings) {
        if (settings == null) return DEFAULT_PORT;
        try {
            var value = settings.port();
            // A port outside the range cannot be listened on, and 0 asks for any free port, which no client
            // can be told in advance.
            return value != null && value > 0 && value <= 65535 ? value : DEFAULT_PORT;
        } catch (RuntimeException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "Workmate's MCP server port could not be read.", error);
            return DEFAULT_PORT;
        }
    }

    private static String token(Tokens tokens) {
        if (tokens == null) return null;
        try {
            var value = tokens.token();
            return value == null || value.isBlank() ? null : value;
        } catch (Exception | LinkageError error) {
            // The secure store may need a password the person has not given yet; that is not a chat failure.
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "Workmate's MCP server token could not be read.", error);
            return null;
        }
    }

    /** Workmate's preference node of this workspace, or null when there is none to read. */
    private static IEclipsePreferences preferences() {
        try {
            // The instance scope answers a node that was never written with the empty node, which reads as
            // "no settings" rather than as a failure; creating it starts no other bundle.
            return InstanceScope.INSTANCE.getNode(PREFERENCES_NODE);
        } catch (RuntimeException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "Workmate's settings node is not available.", error);
            return null;
        }
    }

    private static ISecurePreferences secureStore() {
        try {
            return SecurePreferencesFactory.getDefault();
        } catch (RuntimeException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "The secure store is not available.", error);
            return null;
        }
    }

    private static Settings preferences(IEclipsePreferences node) {
        if (node == null) return null;
        return new Settings() {
            @Override
            public boolean isEnabled() {
                return node.getBoolean(ENABLED, false);
            }

            @Override
            public Integer port() {
                // The preference API answers a non-numeric value by throwing, which the caller turns into
                // the default; a missing one is null rather than a made-up number.
                return node.get(PORT, null) == null ? null : node.getInt(PORT, DEFAULT_PORT);
            }
        };
    }

    private static Tokens secure(ISecurePreferences store) {
        if (store == null) return null;
        return () -> Optional.ofNullable(store.nodeExists(SECURE_NODE) ? store.node(SECURE_NODE) : null)
                .map(node -> {
                    try {
                        return node.get(SECURE_TOKEN_KEY, null);
                    } catch (Exception error) {
                        // A store locked by a password the person has not given is "no token", not a failure.
                        Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "Workmate's MCP server token could not be read.", error);
                        return null;
                    }
                })
                .orElse(null);
    }
}
