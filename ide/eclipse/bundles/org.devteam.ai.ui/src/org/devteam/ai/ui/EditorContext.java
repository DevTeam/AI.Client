package org.devteam.ai.ui;

import java.io.File;
import java.util.ArrayList;
import java.util.List;

import org.eclipse.core.resources.IResource;
import org.eclipse.jface.text.ITextSelection;
import org.eclipse.jface.viewers.ISelection;
import org.eclipse.jface.viewers.IStructuredSelection;
import org.eclipse.ui.IEditorInput;
import org.eclipse.ui.IEditorPart;
import org.eclipse.ui.IWorkbenchPage;
import org.eclipse.ui.IWorkbenchWindow;
import org.eclipse.ui.texteditor.ITextEditor;

import com.google.gson.JsonObject;

/**
 * The items a command adds to the next message: what the editor has selected, the file it shows, or the
 * files picked in the Project Explorer.
 *
 * <p>A selection is sent as its text, not as a file the agent will read later: the person is looking at
 * those lines, and the file on disk may already have changed since the editor was last saved. A whole
 * file is sent as a link, so the agent reads it itself and sees the disk as it is.
 */
final class EditorContext {

    private EditorContext() {
    }

    /** The selection of the editor the command was run in, or nothing when it has no text selected. */
    static List<JsonObject> selection(IWorkbenchWindow window) {
        var editor = activeEditor(window);
        if (editor == null) return List.of();
        var path = pathOf(editor.getEditorInput());
        if (path == null) return List.of();
        if (!(editor instanceof ITextEditor text) || text.getSelectionProvider() == null) return List.of();
        ISelection selection = text.getSelectionProvider().getSelection();
        if (!(selection instanceof ITextSelection selected) || selected.getLength() == 0) return List.of();
        var content = selected.getText();
        if (content == null || content.isBlank()) return List.of();
        var item = ChatContext.selection(nameOf(editor.getEditorInput()), path, selected.getStartLine() + 1, content);
        // The end line goes with the selection, so the chip says which range of the file was added.
        var lastLine = selected.getEndLine() + 1;
        if (lastLine != selected.getStartLine() + 1) item.addProperty("endLine", lastLine);
        return List.of(item);
    }

    /** The file the editor shows, as a whole file the agent reads. */
    static List<JsonObject> file(IWorkbenchWindow window) {
        var editor = activeEditor(window);
        if (editor == null) return List.of();
        var path = pathOf(editor.getEditorInput());
        if (path == null) return List.of();
        return List.of(ChatContext.link(nameOf(editor.getEditorInput()), path, null, null));
    }

    /** Every file of a Project Explorer selection, and every file inside the directories it names. */
    static List<JsonObject> files(ISelection selection) {
        if (!(selection instanceof IStructuredSelection structured)) return List.of();
        var items = new ArrayList<JsonObject>();
        for (var element : structured) {
            if (element instanceof IResource resource) {
                add(resource, items);
            } else if (element instanceof java.io.File file) {
                add(file, items);
            }
        }
        return items;
    }

    private static void add(IResource resource, List<JsonObject> items) {
        if (resource.getLocation() == null) return;
        // A closed project has no location to read, and a file the person removed is not one to send.
        if (!resource.isAccessible()) return;
        if (resource.getType() == IResource.FILE) {
            items.add(ChatContext.link(resource.getName(), resource.getLocation().toOSString(), null, null));
        } else if (resource.getType() == IResource.FOLDER || resource.getType() == IResource.PROJECT) {
            // A directory is one item: the agent lists it itself, which is cheaper than a file per entry.
            items.add(ChatContext.link(resource.getName(), resource.getLocation().toOSString(), null, null));
        }
    }

    private static void add(File file, List<JsonObject> items) {
        if (!file.exists()) return;
        items.add(ChatContext.link(file.getName(), file.getAbsolutePath(), null, null));
    }

    /** The path on disk of an editor's input: a workspace file, or a file opened from outside it. */
    static String pathOf(IEditorInput input) {
        if (input == null) return null;
        var resource = input.getAdapter(IResource.class);
        if (resource != null && resource.getLocation() != null) return resource.getLocation().toOSString();
        var file = input.getAdapter(java.io.File.class);
        return file == null ? null : file.getAbsolutePath();
    }

    /** What a chip calls the editor's input: the file name, or the editor's own title without its path. */
    private static String nameOf(IEditorInput input) {
        if (input == null) return "Selection";
        var resource = input.getAdapter(IResource.class);
        return resource != null ? resource.getName() : input.getName();
    }

    private static IEditorPart activeEditor(IWorkbenchWindow window) {
        IWorkbenchPage page = window == null ? null : window.getActivePage();
        return page == null ? null : page.getActiveEditor();
    }
}
