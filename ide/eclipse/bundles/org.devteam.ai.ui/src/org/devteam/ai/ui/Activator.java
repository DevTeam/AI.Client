package org.devteam.ai.ui;

import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.Status;
import org.eclipse.ui.plugin.AbstractUIPlugin;
import org.osgi.framework.BundleContext;

public final class Activator extends AbstractUIPlugin {

    public static final String PLUGIN_ID = "org.devteam.ai.ui";

    private static Activator plugin;

    @Override
    public void start(BundleContext context) throws Exception {
        super.start(context);
        plugin = this;
    }

    @Override
    public void stop(BundleContext context) throws Exception {
        plugin = null;
        super.stop(context);
    }

    public static Activator getDefault() {
        return plugin;
    }

    static void log(int severity, String message, Throwable error) {
        var instance = getDefault();
        if (instance != null) instance.getLog().log(new Status(severity, PLUGIN_ID, message, error));
    }

    static void warn(String message) {
        log(IStatus.WARNING, message, null);
    }
}
