package org.devteam.ai.ui;

import org.eclipse.jface.preference.FieldEditorPreferencePage;
import org.eclipse.jface.preference.FileFieldEditor;
import org.eclipse.jface.preference.StringFieldEditor;
import org.eclipse.ui.IWorkbench;
import org.eclipse.ui.IWorkbenchPreferencePage;

public final class AgentPreferencePage extends FieldEditorPreferencePage implements IWorkbenchPreferencePage {

    public AgentPreferencePage() {
        super(GRID);
        setPreferenceStore(Activator.getDefault().getPreferenceStore());
        setDescription("The agent the AI Client view starts. It speaks the Agent Client Protocol on its standard streams.\n"
                + "A changed command takes effect with the next new chat.");
    }

    @Override
    public void init(IWorkbench workbench) {
        // Nothing to prepare: the store is set in the constructor.
    }

    @Override
    protected void createFieldEditors() {
        addField(new FileFieldEditor(AgentPreferences.EXECUTABLE, "Agent &executable:", getFieldEditorParent()));
        addField(new StringFieldEditor(AgentPreferences.ARGUMENTS, "&Arguments:", getFieldEditorParent()));
    }
}
