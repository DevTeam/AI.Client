package org.devteam.ai.ui;

import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.Status;
import org.eclipse.ui.PlatformUI;
import org.eclipse.ui.IWorkbench;
import org.eclipse.ui.IWorkbenchListener;
import org.eclipse.ui.plugin.AbstractUIPlugin;
import org.osgi.framework.BundleContext;

public final class Activator extends AbstractUIPlugin {

    public static final String PLUGIN_ID = "org.devteam.ai.ui";

    private static Activator plugin;

    private boolean listeningForShutdown;
    private boolean workbenchShutdown;
    private String hostToStop;

    private final IWorkbenchListener shutdownListener = new IWorkbenchListener() {
        @Override
        public boolean preShutdown(IWorkbench workbench, boolean forced) {
            hostToStop = HostShutdown.hostToStopOnExit(workbench, getBundle());
            return true;
        }

        @Override
        public void postShutdown(IWorkbench workbench) {
            workbenchShutdown = true;
            HostShutdown.stop(hostToStop);
        }
    };

    @Override
    public void start(BundleContext context) throws Exception {
        super.start(context);
        plugin = this;
        addShutdownListener();
    }

    /**
     * A workbench exists only in a UI application: the headless test runtime and other non-UI
     * launches start this bundle too, and they have nothing to ask.
     */
    private void addShutdownListener() {
        try {
            PlatformUI.getWorkbench().addWorkbenchListener(shutdownListener);
            listeningForShutdown = true;
        } catch (IllegalStateException error) {
            // No workbench, so nothing closes one and no Host needs to be offered for stopping.
        }
    }

    @Override
    public void stop(BundleContext context) throws Exception {
        // A bundle can also be refreshed while the workbench is still running.
        if (listeningForShutdown && !workbenchShutdown) HostShutdown.stop(HostShutdown.workspaceAddress());
        try {
            PlatformUI.getWorkbench().removeWorkbenchListener(shutdownListener);
        } catch (IllegalStateException error) {
            // The workbench has already gone; nothing to unregister then.
        }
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
