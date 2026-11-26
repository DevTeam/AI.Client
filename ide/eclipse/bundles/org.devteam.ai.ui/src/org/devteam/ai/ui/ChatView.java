package org.devteam.ai.ui;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;

import org.eclipse.core.runtime.FileLocator;
import org.eclipse.core.runtime.IStatus;
import org.eclipse.swt.SWT;
import org.eclipse.swt.browser.Browser;
import org.eclipse.swt.browser.BrowserFunction;
import org.eclipse.swt.browser.ProgressAdapter;
import org.eclipse.swt.browser.ProgressEvent;
import org.eclipse.swt.widgets.Composite;
import org.eclipse.swt.widgets.Display;
import org.eclipse.ui.IWorkbenchPage;
import org.eclipse.ui.part.ViewPart;

import com.google.gson.Gson;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

/**
 * The AI Client view: a page shipped in this bundle ({@code web/chat.html}) that draws the chat, and
 * the bridge between it and {@link ChatController}. The page calls the {@code aiClient*} functions;
 * Java hands it events through {@code window.aiChat.receive}.
 */
public final class ChatView extends ViewPart {

    private static final Gson GSON = new Gson();

    private Browser browser;
    private ChatController controller;
    private final List<JsonObject> waiting = new ArrayList<>();
    private boolean loaded;

    @Override
    public void createPartControl(Composite parent) {
        // Edge (WebView2) on Windows; the platform's own engine elsewhere.
        browser = new Browser(parent, Platform.isWindows() ? SWT.EDGE : SWT.NONE);
        controller = new ChatController(this::post, AgentPreferences::command);
        new Function("aiClientSend", arguments -> {
            controller.send(String.valueOf(arguments[0]), WorkspaceLocation.current(getSite().getWorkbenchWindow()));
            return null;
        });
        new Function("aiClientCancel", arguments -> {
            controller.cancel();
            return null;
        });
        new Function("aiClientPermission", arguments -> {
            controller.answerPermission(String.valueOf(arguments[0]), arguments[1] == null ? null : String.valueOf(arguments[1]));
            return null;
        });
        new Function("aiClientNewChat", arguments -> {
            controller.newChat();
            return null;
        });
        new Function("aiClientRetry", arguments -> {
            controller.retry();
            return null;
        });
        new Function("aiClientAnswer", arguments -> {
            var id = String.valueOf(arguments[0]);
            var action = arguments[1] == null ? null : String.valueOf(arguments[1]);
            JsonObject content = null;
            if (arguments.length > 2 && arguments[2] != null) {
                // The page sends the form's content as a JSON string, so no object crosses as script.
                var json = String.valueOf(arguments[2]);
                var parsed = JsonParser.parseString(json);
                if (parsed.isJsonObject()) content = parsed.getAsJsonObject();
            }
            controller.answerQuestion(id, action, content);
            return null;
        });
        new Function("aiClientChoose", arguments -> {
            // A setting of the session: the approval mode, the model or the reasoning level.
            controller.choose(argument(arguments, 0), argument(arguments, 1), argument(arguments, 2));
            return null;
        });
        new Function("aiClientOpen", arguments -> {
            // A file a tool call touched, at the line it names; the page sends the line as text.
            var line = argument(arguments, 1);
            WorkspaceFiles.open(page(), argument(arguments, 0), line == null || line.isBlank() ? null : Integer.valueOf(line));
            return null;
        });
        new Function("aiClientCompare", arguments -> {
            // A tool call's diff, shown as the file before and after the change.
            WorkspaceFiles.compare(page(), argument(arguments, 0), argument(arguments, 1));
            return null;
        });
        browser.addProgressListener(new ProgressAdapter() {
            @Override
            public void completed(ProgressEvent event) {
                loaded = true;
                waiting.forEach(ChatView.this::deliver);
                waiting.clear();
            }
        });
        try {
            var page = FileLocator.toFileURL(Activator.getDefault().getBundle().getEntry("web/chat.html"));
            browser.setUrl(page.toString());
        } catch (IOException error) {
            Activator.log(IStatus.ERROR, "The chat page could not be loaded.", error);
            showPageFailure(error);
        }
    }

    /**
     * The page itself is missing: nothing of the chat can be drawn, and its stylesheet is likely gone
     * too, so the fallback carries no colours of its own and stays plain semantic markup.
     */
    private void showPageFailure(IOException error) {
        var message = "The chat page could not be loaded: "
                + (error.getMessage() == null ? "no reason given" : error.getMessage());
        browser.setText("<html><head><meta charset=\"utf-8\"></head><body>"
                + "<h3>" + escape(message) + "</h3>"
                + "<p>The AI Client bundle is damaged or was installed only partly. "
                + "Reinstall it and restart Eclipse.</p></body></html>");
    }

    /** Text from an error goes into markup here, so it is escaped: it may quote any path or message. */
    private static String escape(String text) {
        return text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;");
    }

    /** A value the page passed through its bridge; null for an argument that is absent or null. */
    private static String argument(Object[] arguments, int index) {
        return arguments.length > index && arguments[index] != null ? String.valueOf(arguments[index]) : null;
    }

    /** The page of this view, for the editors and comparisons a link opens. */
    private IWorkbenchPage page() {
        return getSite() == null ? null : getSite().getWorkbenchWindow().getActivePage();
    }

    @Override
    public void setFocus() {
        browser.setFocus();
    }

    @Override
    public void dispose() {
        if (controller != null) controller.dispose();
        super.dispose();
    }

    /** From any thread: the event reaches the page on the UI thread, after the page has loaded. */
    private void post(JsonObject event) {
        var display = Display.getDefault();
        display.asyncExec(() -> {
            if (browser == null || browser.isDisposed()) return;
            if (loaded) deliver(event);
            else waiting.add(event);
        });
    }

    private void deliver(JsonObject event) {
        // The event travels as a JSON string literal, which the page parses: no Java string reaches
        // the page as script.
        browser.execute("window.aiChat && window.aiChat.receive(" + GSON.toJson(event.toString()) + ");");
    }

    @FunctionalInterface
    private interface Body {
        Object call(Object[] arguments);
    }

    private final class Function extends BrowserFunction {
        private final Body body;

        Function(String name, Body body) {
            super(browser, name);
            this.body = body;
        }

        @Override
        public Object function(Object[] arguments) {
            try {
                return body.call(arguments);
            } catch (RuntimeException error) {
                Activator.log(IStatus.ERROR, "The chat page's call to " + getName() + " failed.", error);
                return null;
            }
        }
    }

    private static final class Platform {
        static boolean isWindows() {
            return System.getProperty("os.name", "").startsWith("Windows");
        }
    }
}
