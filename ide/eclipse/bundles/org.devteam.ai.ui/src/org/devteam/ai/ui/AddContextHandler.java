package org.devteam.ai.ui;

import java.util.List;

import org.eclipse.core.commands.AbstractHandler;
import org.eclipse.core.commands.ExecutionEvent;
import org.eclipse.core.commands.ExecutionException;
import org.eclipse.jface.viewers.ISelection;
import org.eclipse.ui.IWorkbenchWindow;
import org.eclipse.ui.handlers.HandlerUtil;

import com.google.gson.JsonObject;

/**
 * The commands that add something to the chat's next message: the editor's selection, the editor's file,
 * and the files chosen in the Project Explorer.
 *
 * <p>The view is opened and brought forward, because the person is about to write the message there and
 * has to see what was added. The items go to the page, which draws them above the composer; a message is
 * sent only when they write one, so a command never sends anything by itself.
 */
public final class AddContextHandler extends AbstractHandler {

    static final String SELECTION = "org.devteam.ai.ui.addSelection";
    static final String FILE = "org.devteam.ai.ui.addFile";
    static final String FILES = "org.devteam.ai.ui.addResources";

    @Override
    public Object execute(ExecutionEvent event) throws ExecutionException {
        var window = HandlerUtil.getActiveWorkbenchWindow(event);
        if (window == null) return null;
        var command = event.getCommand() == null ? null : event.getCommand().getId();
        var items = items(command, window, HandlerUtil.getCurrentSelection(event));
        if (items.isEmpty()) {
            // Nothing to add is not a failure: a command run with no selection leaves the chat as it was.
            return null;
        }
        var page = ChatView.open(window);
        if (page != null) page.addContext(items);
        return null;
    }

    private static List<JsonObject> items(String command, IWorkbenchWindow window, ISelection selection) {
        if (SELECTION.equals(command)) return EditorContext.selection(window);
        if (FILE.equals(command)) return EditorContext.file(window);
        if (FILES.equals(command)) return EditorContext.files(selection);
        return List.of();
    }
}
