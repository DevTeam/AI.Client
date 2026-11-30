package org.devteam.ai.ui;

import org.eclipse.jface.preference.BooleanFieldEditor;
import org.eclipse.jface.preference.FieldEditorPreferencePage;
import org.eclipse.jface.preference.FileFieldEditor;
import org.eclipse.jface.preference.StringFieldEditor;
import org.eclipse.ui.IWorkbench;
import org.eclipse.ui.IWorkbenchPreferencePage;

public final class AgentPreferencePage extends FieldEditorPreferencePage implements IWorkbenchPreferencePage {

    public AgentPreferencePage() {
        super(GRID);
        setPreferenceStore(Activator.getDefault().getPreferenceStore());
        setDescription("Storage changes apply to the next new ACP chat or when reopening the AI view."
                + " Leave the executable empty to use the bundled Host in ACP Chat.");
    }

    @Override
    public void init(IWorkbench workbench) {
        // Nothing to prepare: the store is set in the constructor.
    }

    @Override
    protected void createFieldEditors() {
        addField(new BooleanFieldEditor(AgentPreferences.WORKSPACE_DATA,
                "Store bundled Host data in this &workspace", getFieldEditorParent()));
        var executable = new FileFieldEditor(AgentPreferences.EXECUTABLE, "Custom agent &executable:", getFieldEditorParent());
        executable.setEmptyStringAllowed(true);
        addField(executable);
        addField(new StringFieldEditor(AgentPreferences.ARGUMENTS, "&Arguments:", getFieldEditorParent()));
    }
}
