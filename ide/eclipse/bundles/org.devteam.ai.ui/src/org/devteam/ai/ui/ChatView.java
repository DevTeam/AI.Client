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
import org.eclipse.swt.graphics.RGB;
import org.eclipse.swt.widgets.Composite;
import org.eclipse.swt.widgets.Display;
import org.eclipse.ui.IWorkbenchPage;
import org.eclipse.ui.IWorkbenchWindow;
import org.eclipse.ui.PartInitException;
import org.eclipse.ui.part.ViewPart;

import com.google.gson.Gson;
import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

/**
 * The AI Client view: a page shipped in this bundle ({@code web/chat.html}) that draws the chat, and
 * the bridge between it and {@link ChatController}. The page calls the {@code aiClient*} functions;
 * Java hands it events through {@code window.aiChat.receive}.
 */
public final class ChatView extends ViewPart {

    private static final Gson GSON = new Gson();

    /** The view's id, as {@code plugin.xml} declares it. */
    static final String VIEW_ID = "org.devteam.ai.ui.chatView";

    private Browser browser;
    private ChatController controller;
    private final List<JsonObject> waiting = new ArrayList<>();
    private boolean loaded;
    /** The theme the page was last told about, so the same one is not sent again on every restyle. */
    private String theme;

    @Override
    public void createPartControl(Composite parent) {
        // Edge (WebView2) on Windows; the platform's own engine elsewhere.
        browser = new Browser(parent, Platform.isWindows() ? SWT.EDGE : SWT.NONE);
        controller = new ChatController(this::post, AgentPreferences::command);
        new Function("aiClientSend", arguments -> {
            controller.send(String.valueOf(arguments[0]), WorkspaceLocation.current(getSite().getWorkbenchWindow()),
                    context(arguments));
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
        new Function("aiClientOpenInClient", arguments -> {
            // The chat in AI Client's own window, for what the view does not offer: history, branches,
            // reviews and widgets. The controller says where, and is null before a session exists.
            WorkspaceFiles.openInBrowser(controller.openUrl());
            return null;
        });
        new Function("aiClientWorkmateSettings", arguments -> {
            // Where the person turns the 1C:EDT tools on. The page never picks a page id itself.
            WorkmateSettings.open();
            return null;
        });
        // The workbench restyles a widget when the theme changes, and the colour the view stands on is
        // what the page must match. Reading the colour rather than the theme's name follows whatever
        // theme is in force, including another product's; the skin event is how Eclipse reports it.
        browser.addListener(SWT.Skin, event -> syncTheme());
        browser.addProgressListener(new ProgressAdapter() {
            @Override
            public void completed(ProgressEvent event) {
                loaded = true;
                waiting.forEach(ChatView.this::deliver);
                waiting.clear();
                sayWhyNoWorkmate();
            }
        });
        try {
            var page = FileLocator.toFileURL(Activator.getDefault().getBundle().getEntry("web/chat.html"));
            // The theme goes with the address, so the first drawing already has the right colours: a
            // dark workbench never shows the page light for a moment.
            theme = ChatTheme.of(background());
            browser.setUrl(page + (page.getQuery() == null ? "?" : "&") + "theme=" + theme);
        } catch (IOException error) {
            Activator.log(IStatus.ERROR, "The chat page could not be loaded.", error);
            showPageFailure(error);
        }
    }

    /**
     * The colour the page stands on: the view's own container, which a theme paints, or the workbench's
     * window background when nothing painted it.
     */
    private RGB background() {
        var composite = browser.getParent();
        if (composite != null && !composite.isDisposed() && composite.getBackground() != null) {
            // A container that was never given a colour inherits one, so this answers for both.
            return composite.getBackground().getRGB();
        }
        return browser.getDisplay().getSystemColor(SWT.COLOR_WIDGET_BACKGROUND).getRGB();
    }

    /** Brings the page to the theme of the workbench; an unchanged theme sends nothing. */
    private void syncTheme() {
        if (browser == null || browser.isDisposed()) return;
        var decided = ChatTheme.of(background());
        if (decided.equals(theme)) return;
        theme = decided;
        if (!loaded) return;
        var event = new JsonObject();
        event.addProperty("type", "theme");
        event.addProperty("value", decided);
        post(event);
    }

    /**
     * Tells the page why the 1C:EDT tools are not there, once it is loaded. A Workmate that is not
     * installed says nothing: a workbench without 1C:EDT is not missing anything. One that is installed but
     * switched off, or without a token, is a server the person can turn on, so the note says which it is.
     */
    private void sayWhyNoWorkmate() {
        var problem = WorkmateServers.problem();
        if (problem == null) return;
        var event = new JsonObject();
        event.addProperty("type", "notice");
        event.addProperty("text", problem);
        post(event);
    }

    /** Opens Workmate's own preference page, so the server can be switched on where it is configured. */
    void openWorkmateSettings() {
        WorkmateSettings.open();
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

    /**
     * The context items of a message: the page sends them as a JSON array string, so nothing crosses as
     * script and the items are the ones it drew.
     */
    private static List<JsonObject> context(Object[] arguments) {
        var json = argument(arguments, 1);
        if (json == null || json.isBlank()) return List.of();
        var parsed = JsonParser.parseString(json);
        if (!parsed.isJsonArray()) return List.of();
        var items = new ArrayList<JsonObject>();
        for (var item : parsed.getAsJsonArray()) {
            if (item != null && item.isJsonObject()) items.add(item.getAsJsonObject());
        }
        return items;
    }

    /** The page of this view, for the editors and comparisons a link opens. */
    private IWorkbenchPage page() {
        return getSite() == null ? null : getSite().getWorkbenchWindow().getActivePage();
    }

    /**
     * Opens the view of a window, or brings the open one forward, so what a command added is where the
     * person is about to type. Null when the view cannot be opened: the workspace is closing, or the
     * workbench has no page for it.
     */
    static ChatView open(IWorkbenchWindow window) {
        var page = window == null ? null : window.getActivePage();
        if (page == null) return null;
        try {
            var view = (ChatView) page.showView(VIEW_ID);
            page.activate(view);
            return view;
        } catch (PartInitException | ClassCastException error) {
            Activator.log(IStatus.ERROR, "The AI Client view could not be opened.", error);
            return null;
        }
    }

    /** The items a command added to the next message; the page shows them above the composer. */
    void addContext(List<JsonObject> items) {
        if (items == null || items.isEmpty()) return;
        var event = new JsonObject();
        event.addProperty("type", "context");
        var list = new JsonArray();
        items.forEach(list::add);
        event.add("items", list);
        post(event);
        // A page that has not loaded yet holds the event until it has, so nothing is lost; a page that
        // has takes the typing area, which is where the message is written.
        if (browser != null && !browser.isDisposed()) browser.setFocus();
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
