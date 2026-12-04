package org.devteam.ai.ui;

import org.eclipse.jface.dialogs.ErrorDialog;
import org.eclipse.jface.dialogs.MessageDialog;
import org.eclipse.jface.preference.BooleanFieldEditor;
import org.eclipse.jface.preference.ComboFieldEditor;
import org.eclipse.jface.preference.FieldEditorPreferencePage;
import org.eclipse.jface.preference.FileFieldEditor;
import org.eclipse.jface.preference.StringFieldEditor;
import org.eclipse.swt.widgets.Shell;
import org.eclipse.ui.IWorkbench;
import org.eclipse.ui.IWorkbenchPreferencePage;
import org.eclipse.ui.IWorkbenchWindow;
import org.eclipse.ui.PartInitException;

public final class AgentPreferencePage extends FieldEditorPreferencePage implements IWorkbenchPreferencePage {
    private IWorkbench workbench;

    public AgentPreferencePage() {
        super(GRID);
        setPreferenceStore(Activator.getDefault().getPreferenceStore());
        setDescription("Storage changes apply to the next new ACP chat or when reopening the AI view."
                + " Leave the executable empty to use the bundled Host in ACP Chat.");
    }

    @Override
    public void init(IWorkbench workbench) {
        this.workbench = workbench;
    }

    @Override
    protected void createFieldEditors() {
        addField(new BooleanFieldEditor(AgentPreferences.WORKSPACE_DATA,
                "Save data in &workspace", getFieldEditorParent()));
        addField(new ComboFieldEditor(AgentPreferences.HOST_ON_EXIT, "Workspace Host on exit:",
                new String[][] {
                    {"Ask", AgentPreferences.ASK},
                    {"Leave it running", AgentPreferences.KEEP_RUNNING},
                    {"Stop the Host", AgentPreferences.STOP}
                }, getFieldEditorParent()));
        var executable = new FileFieldEditor(AgentPreferences.EXECUTABLE, "Custom agent &executable:", getFieldEditorParent());
        executable.setEmptyStringAllowed(true);
        addField(executable);
        addField(new StringFieldEditor(AgentPreferences.ARGUMENTS, "&Arguments:", getFieldEditorParent()));
    }

    @Override
    public boolean performOk() {
        var store = getPreferenceStore();
        var previous = store.getBoolean(AgentPreferences.WORKSPACE_DATA);
        if (!super.performOk()) return false;
        if (previous != store.getBoolean(AgentPreferences.WORKSPACE_DATA)) {
            var window = workbench.getActiveWorkbenchWindow();
            var shell = getShell();
            if (window != null) shell.getDisplay().asyncExec(() -> offerToRefreshAi(window, shell));
        }
        return true;
    }

    private void offerToRefreshAi(IWorkbenchWindow window, Shell preferencesShell) {
        var page = window.getActivePage();
        var shell = preferencesShell.isDisposed() ? window.getShell() : preferencesShell;
        if (page == null || shell == null || shell.isDisposed()) return;

        var view = page.findViewReference(WebChatView.VIEW_ID);
        var action = view == null ? "Open AI" : "Reopen AI";
        var prompt = new MessageDialog(shell, "AI Client Storage", null,
                action + " to connect to the Host for the selected data directory?",
                MessageDialog.QUESTION, new String[] {action, "Later"}, 0);
        if (prompt.open() != 0) return;

        try {
            if (view != null) page.hideView(view);
            page.showView(WebChatView.VIEW_ID);
        } catch (PartInitException error) {
            ErrorDialog.openError(shell, "AI Client", "Could not open the AI view.", error.getStatus());
        }
    }
}
