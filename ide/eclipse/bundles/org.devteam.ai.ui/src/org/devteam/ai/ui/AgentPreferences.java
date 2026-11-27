package org.devteam.ai.ui;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;

import org.eclipse.core.runtime.preferences.AbstractPreferenceInitializer;

/**
 * Which agent the chat starts. The command is a setting, so any ACP agent can stand in for AI Client;
 * the default is the installed AI Client Host in ACP mode.
 */
public final class AgentPreferences extends AbstractPreferenceInitializer {

    public static final String EXECUTABLE = "agentExecutable";
    public static final String ARGUMENTS = "agentArguments";
    public static final String HOST_EXECUTABLE = "hostExecutable";

    @Override
    public void initializeDefaultPreferences() {
        var store = Activator.getDefault().getPreferenceStore();
        store.setDefault(EXECUTABLE, defaultExecutable());
        store.setDefault(ARGUMENTS, "acp");
        store.setDefault(HOST_EXECUTABLE, defaultExecutable());
    }

    static String hostExecutable() {
        return Activator.getDefault().getPreferenceStore().getString(HOST_EXECUTABLE).trim();
    }

    static boolean usesHostAgent() {
        var command = command();
        return command.size() > 1 && hostExecutable().equals(command.get(0)) && "acp".equals(command.get(1));
    }

    /** The executable and its arguments as the preferences say; arguments are split on white space. */
    static List<String> command() {
        var store = Activator.getDefault().getPreferenceStore();
        var command = new ArrayList<String>();
        command.add(store.getString(EXECUTABLE).trim());
        for (var argument : store.getString(ARGUMENTS).trim().split("\\s+")) {
            if (!argument.isEmpty()) command.add(argument);
        }
        return command;
    }

    /** Where the Windows installer puts the Host; elsewhere the Host is expected on the PATH. */
    private static String defaultExecutable() {
        var localAppData = System.getenv("LOCALAPPDATA");
        if (localAppData != null) {
            var installed = Path.of(localAppData, "Programs", "AI Client Host", "AI.Host.exe");
            if (Files.isRegularFile(installed)) return installed.toString();
        }
        return System.getProperty("os.name", "").startsWith("Windows") ? "AI.Host.exe" : "AI.Host";
    }
}
