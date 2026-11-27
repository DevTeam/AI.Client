package org.devteam.ai.ui;

import java.util.Arrays;

import org.eclipse.core.resources.IProject;
import org.eclipse.core.resources.IResource;
import org.eclipse.core.resources.ResourcesPlugin;
import org.eclipse.ui.IWorkbenchWindow;

/**
 * The directory a chat works in: the project of the active editor, or else the first open project,
 * or else the workspace. Each Eclipse project is one AI Client project, found by its location.
 */
final class WorkspaceLocation {

    private WorkspaceLocation() {
    }

    static String root() {
        return ResourcesPlugin.getWorkspace().getRoot().getLocation().toOSString();
    }

    /** Call on the UI thread: it reads the active editor. */
    static String current(IWorkbenchWindow window) {
        var page = window == null ? null : window.getActivePage();
        var editor = page == null ? null : page.getActiveEditor();
        if (editor != null) {
            var resource = editor.getEditorInput().getAdapter(IResource.class);
            if (resource != null && resource.getProject() != null && resource.getProject().getLocation() != null) {
                return resource.getProject().getLocation().toOSString();
            }
        }

        var workspace = ResourcesPlugin.getWorkspace().getRoot();
        return Arrays.stream(workspace.getProjects())
                .filter(IProject::isOpen)
                .filter(project -> project.getLocation() != null)
                .map(project -> project.getLocation().toOSString())
                .findFirst()
                .orElse(workspace.getLocation().toOSString());
    }
}
