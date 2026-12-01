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

    private final IWorkbenchListener shutdownListener = new IWorkbenchListener() {
        @Override
        public boolean preShutdown(IWorkbench workbench, boolean forced) {
            // Asked while the display is still alive, which is what a question needs. A Host outlives
            // the workbench by design, so closing it here and only with consent is what keeps an
            // upgraded plugin from finding the previous build's Host (docs/42-ide-integration-acp.md).
            HostShutdown.offerStopOnExit();
            return true;
        }

        @Override
        public void postShutdown(IWorkbench workbench) {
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
        } catch (IllegalStateException error) {
            // No workbench, so nothing closes one and no Host needs to be offered for stopping.
        }
    }

    @Override
    public void stop(BundleContext context) throws Exception {
        // Covers a plugin that stops without the workbench closing, such as a reload; the listener
        // above already asked when the workbench itself is going away, and the offer happens once.
        HostShutdown.offerStopOnExit();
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
