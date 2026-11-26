package org.devteam.ai.workmate;

import org.eclipse.core.runtime.Plugin;
import org.eclipse.core.runtime.Status;
import org.osgi.framework.BundleContext;

/**
 * The bundle that reads the Workmate plugin's MCP server settings, so the chat can offer the 1C:EDT tools
 * the model would otherwise not have.
 *
 * <p>It is a separate bundle so that a workbench without Workmate still installs and runs the chat: the
 * settings are reached by node and key rather than by class, and nothing here fails when they are absent.
 */
public final class Activator extends Plugin {

    private static final String PLUGIN_ID = "org.devteam.ai.workmate";

    private static Activator instance;

    public static Activator getDefault() {
        return instance;
    }

    public static String pluginId() {
        return PLUGIN_ID;
    }

    @Override
    public void start(BundleContext context) throws Exception {
        super.start(context);
        instance = this;
    }

    @Override
    public void stop(BundleContext context) throws Exception {
        instance = null;
        super.stop(context);
    }

    /** Writes to the workspace's error log; a missing log only means there is nowhere to report. */
    static void log(int severity, String message, Throwable error) {
        var plugin = instance;
        if (plugin == null || plugin.getLog() == null) return;
        plugin.getLog().log(new Status(severity, PLUGIN_ID, message, error));
    }
}
