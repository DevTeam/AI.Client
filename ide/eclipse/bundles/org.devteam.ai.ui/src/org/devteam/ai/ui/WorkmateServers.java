package org.devteam.ai.ui;

import org.eclipse.core.runtime.Platform;
import org.osgi.framework.Bundle;

import com.google.gson.JsonObject;

/**
 * Workmate's MCP server as a session gets it, reached without a dependency on that product's bundles.
 *
 * <p>The class that builds the entry lives in {@code org.devteam.ai.workmate}, which is installed only
 * where 1C:EDT is. Asking that bundle for the class means a workbench without Workmate loses nothing but
 * the 1C:EDT tools: the chat installs, starts and runs, and this answers null. A bundle that cannot answer
 * is a missing feature, never a failed session.
 */
final class WorkmateServers {

    /** The bundle that turns Workmate's settings into an ACP entry. Optional, so it is never required. */
    private static final String BUNDLE = "org.devteam.ai.workmate";
    private static final String ENTRY_CLASS = "org.devteam.ai.workmate.WorkmateServerEntry";

    private WorkmateServers() {
    }

    /** The entry for {@code session/new}, or null when there is no usable server. */
    static JsonObject entry() {
        var type = load(ENTRY_CLASS);
        if (type == null) return null;
        try {
            var entry = type.getMethod("current").invoke(null);
            return entry instanceof JsonObject json ? json : null;
        } catch (ReflectiveOperationException | RuntimeException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING,
                    "Workmate's MCP server could not be prepared for the session.", error);
            return null;
        }
    }

    /** Why the 1C:EDT tools are not offered, or null when they are or Workmate is not installed at all. */
    static String problem() {
        var type = load(ENTRY_CLASS);
        if (type == null) return null;
        try {
            var problem = type.getMethod("problem").invoke(null);
            return problem instanceof String text && !text.isBlank() ? text : null;
        } catch (ReflectiveOperationException | RuntimeException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING,
                    "Workmate's MCP server state could not be read.", error);
            return null;
        }
    }

    /** A class of the Workmate bundle, or null when that bundle is missing or cannot be resolved. */
    private static Class<?> load(String name) {
        Bundle bundle = Platform.getBundle(BUNDLE);
        // Only a bundle that is resolved can be asked for a class: an unresolved one throws, and the reason
        // would be a missing dependency of a product that need not be there.
        if (bundle == null) return null;
        switch (bundle.getState()) {
            case Bundle.RESOLVED, Bundle.STARTING, Bundle.ACTIVE -> { }
            default -> {
                return null;
            }
        }
        try {
            return bundle.loadClass(name);
        } catch (ClassNotFoundException | LinkageError error) {
            Activator.log(org.eclipse.core.runtime.IStatus.WARNING, "Workmate's MCP entry could not be loaded.", error);
            return null;
        }
    }
}
