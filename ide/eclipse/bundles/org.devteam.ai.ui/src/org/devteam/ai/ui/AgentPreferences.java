package org.devteam.ai.ui;

import java.util.ArrayList;
import java.util.List;

import org.eclipse.core.runtime.preferences.AbstractPreferenceInitializer;

/**
 * Which agent the chat starts. The command is a setting, so any ACP agent can stand in for AI Client;
 * the default is the bundled AI Client Host in ACP mode.
 */
public final class AgentPreferences extends AbstractPreferenceInitializer {

    public static final String EXECUTABLE = "agentExecutable";
    public static final String ARGUMENTS = "agentArguments";
    public static final String WORKSPACE_DATA = "workspaceData";
    static final String HOST_ON_EXIT = "hostOnExit";
    static final String ASK = "ask";
    static final String KEEP_RUNNING = "keepRunning";
    static final String STOP = "stop";

    @Override
    public void initializeDefaultPreferences() {
        var store = Activator.getDefault().getPreferenceStore();
        store.setDefault(EXECUTABLE, "");
        store.setDefault(ARGUMENTS, "acp");
        store.setDefault(WORKSPACE_DATA, true);
        store.setDefault(HOST_ON_EXIT, ASK);
    }

    static boolean usesHostAgent() {
        return Activator.getDefault().getPreferenceStore().getString(EXECUTABLE).isBlank();
    }

    static boolean usesWorkspaceData() {
        return Activator.getDefault().getPreferenceStore().getBoolean(WORKSPACE_DATA);
    }

    /** The executable and its arguments as the preferences say; arguments are split on white space. */
    static List<String> command() {
        var store = Activator.getDefault().getPreferenceStore();
        var executable = store.getString(EXECUTABLE).trim();
        if (executable.isEmpty()) return List.of();
        var command = new ArrayList<String>();
        command.add(executable);
        for (var argument : store.getString(ARGUMENTS).trim().split("\\s+")) {
            if (!argument.isEmpty()) command.add(argument);
        }
        return command;
    }

}
