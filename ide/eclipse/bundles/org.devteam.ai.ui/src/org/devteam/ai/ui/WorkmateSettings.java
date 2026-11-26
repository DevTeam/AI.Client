package org.devteam.ai.ui;

import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.RegistryFactory;
import org.eclipse.swt.widgets.Shell;
import org.eclipse.ui.PlatformUI;
import org.eclipse.ui.dialogs.PreferencesUtil;

/**
 * Workmate's own preference page, where its MCP server is switched on.
 *
 * <p>The page's id belongs to a product that need not be installed, so it is found rather than written
 * down: the preference page contributed under Workmate's own name is the one. Nothing here fails when
 * Workmate is absent; the action that calls it is shown only when Workmate says it is installed.
 */
final class WorkmateSettings {

    /** The plugin whose preference page configures the server. */
    private static final String CONTRIBUTOR = "com.e1c.edt.ai.mcp.ui";
    private static final String POINT = "org.eclipse.ui.preferencePages";

    private WorkmateSettings() {
    }

    /** Opens the page, or says in the error log why there was none. */
    static void open() {
        var shell = activeShell();
        if (shell == null || shell.isDisposed()) return;
        var id = pageId();
        if (id == null) {
            Activator.log(IStatus.WARNING, "Workmate has no preference page to open.", null);
            return;
        }
        // The page may sit under a category; naming it as the only one to show selects it in the dialog.
        PreferencesUtil.createPreferenceDialogOn(shell, id, new String[] { id }, null).open();
    }

    /** The id of Workmate's preference page, or the first page it contributes, or null when it has none. */
    private static String pageId() {
        try {
            var registry = RegistryFactory.getRegistry();
            if (registry == null) return null;
            String first = null;
            for (var extension : registry.getExtensionPoint(POINT).getExtensions()) {
                if (!CONTRIBUTOR.equals(extension.getContributor().getName())) continue;
                for (var configuration : extension.getConfigurationElements()) {
                    if (!"page".equals(configuration.getName())) continue;
                    var id = configuration.getAttribute("id");
                    if (id == null) continue;
                    // The product's own page is preferred; any other of its pages is better than nothing.
                    if (id.equals(CONTRIBUTOR) || id.startsWith(CONTRIBUTOR + ".")) return id;
                    if (first == null) first = id;
                }
            }
            return first;
        } catch (RuntimeException | LinkageError error) {
            Activator.log(IStatus.WARNING, "Workmate's preference page could not be looked up.", error);
            return null;
        }
    }

    private static Shell activeShell() {
        var workbench = PlatformUI.getWorkbench();
        var window = workbench == null ? null : workbench.getActiveWorkbenchWindow();
        return window == null ? null : window.getShell();
    }
}
