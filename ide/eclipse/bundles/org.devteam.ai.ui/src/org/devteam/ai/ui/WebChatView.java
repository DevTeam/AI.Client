package org.devteam.ai.ui;

import java.net.URI;
import java.util.Arrays;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.ExecutionException;

import org.eclipse.core.resources.IResource;
import org.eclipse.core.runtime.Adapters;
import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.Platform;
import org.eclipse.jface.util.LocalSelectionTransfer;
import org.eclipse.jface.viewers.IStructuredSelection;
import org.eclipse.swt.SWT;
import org.eclipse.swt.SWTError;
import org.eclipse.swt.SWTException;
import org.eclipse.swt.browser.Browser;
import org.eclipse.swt.browser.BrowserFunction;
import org.eclipse.swt.browser.LocationAdapter;
import org.eclipse.swt.browser.LocationEvent;
import org.eclipse.swt.custom.StackLayout;
import org.eclipse.swt.layout.GridData;
import org.eclipse.swt.layout.GridLayout;
import org.eclipse.swt.program.Program;
import org.eclipse.swt.widgets.Button;
import org.eclipse.swt.widgets.Composite;
import org.eclipse.swt.widgets.Display;
import org.eclipse.swt.widgets.Label;
import org.eclipse.ui.part.ViewPart;

import com.google.gson.JsonArray;

/** Shows the Host's regular AI.Web app for the Eclipse workspace. */
public final class WebChatView extends ViewPart {
    static final String VIEW_ID = "org.devteam.ai.ui.chatView";

    private static final int HEALTH_INTERVAL_MS = 5000;
    private static final int RECOVERY_RETRY_MS = 15000;
    private static final int POINTER_CHECK_INTERVAL_MS = 50;

    private final Runnable hostCheck = this::checkHost;
    private final Runnable pointerCheck = this::checkPointer;
    private Composite content;
    private Display display;
    private StackLayout layout;
    private Composite status;
    private Label message;
    private Button retry;
    private Browser browser;
    private URI webUrl;
    private URI resumeUrl;
    private int failedHealthChecks;
    private boolean workspaceData;
    private boolean connecting;
    private boolean disposed;
    private boolean watchingPointer;
    private boolean pointerWasInside;

    @Override
    public void createPartControl(Composite parent) {
        workspaceData = AgentPreferences.usesWorkspaceData();
        display = parent.getDisplay();
        content = new Composite(parent, SWT.NONE);
        layout = new StackLayout();
        content.setLayout(layout);
        status = new Composite(content, SWT.NONE);
        status.setLayout(new GridLayout());
        message = new Label(status, SWT.WRAP);
        message.setLayoutData(new GridData(SWT.FILL, SWT.TOP, true, false));
        retry = new Button(status, SWT.PUSH);
        retry.setText("Retry");
        retry.addListener(SWT.Selection, event -> openWorkspace());
        openWorkspace();
    }

    private void openWorkspace() {
        if (disposed || content == null || content.isDisposed() || connecting || webUrl != null) return;
        display.timerExec(-1, hostCheck);
        var workspaceRoot = WorkspaceLocation.root();
        connecting = true;
        showStatus(resumeUrl == null ? "Opening AI Client…" : "Reconnecting to AI Client…", false);

        var servers = new JsonArray();
        var workmate = WorkmateServers.entry();
        if (workmate != null) servers.add(workmate);
        CompletableFuture.supplyAsync(() -> {
            try {
                return WorkspaceHost.open(workspaceRoot, servers, workspaceData);
            } catch (InterruptedException error) {
                Thread.currentThread().interrupt();
                throw new CompletionException(error);
            } catch (ExecutionException error) {
                throw new CompletionException(error.getCause());
            } catch (Exception error) {
                throw new CompletionException(error);
            }
        }).whenComplete((url, error) -> {
            if (display.isDisposed()) return;
            display.asyncExec(() -> finished(url, error));
        });
    }

    private void finished(URI url, Throwable error) {
        if (disposed || content.isDisposed()) return;
        connecting = false;
        if (error == null) {
            try {
                if (browser == null) createBrowser();
                webUrl = WorkspaceHost.restoreLocation(url, resumeUrl);
                if (!browser.setUrl(webUrl.toString())) {
                    throw new IllegalStateException("The embedded browser could not open the Host.");
                }
                resumeUrl = null;
                failedHealthChecks = 0;
                layout.topControl = browser;
                content.layout();
                display.timerExec(HEALTH_INTERVAL_MS, hostCheck);
            } catch (SWTError | IllegalStateException openError) {
                webUrl = null;
                connectionFailed(openError);
            }
        } else {
            connectionFailed(error instanceof CompletionException && error.getCause() != null ? error.getCause() : error);
        }
    }

    private void checkHost() {
        if (disposed || content.isDisposed()) return;
        var address = webUrl;
        if (address == null) {
            openWorkspace();
            return;
        }
        CompletableFuture.supplyAsync(() -> WorkspaceHost.isHealthy(address)).thenAccept(healthy -> {
            if (display.isDisposed()) return;
            display.asyncExec(() -> {
                if (disposed || content.isDisposed() || webUrl != address) return;
                failedHealthChecks = healthy ? 0 : failedHealthChecks + 1;
                if (failedHealthChecks < 2) {
                    display.timerExec(HEALTH_INTERVAL_MS, hostCheck);
                    return;
                }
                resumeUrl = currentLocation();
                webUrl = null;
                openWorkspace();
            });
        });
    }

    private URI currentLocation() {
        try {
            // Blazor updates its history without loading a page, so the SWT URL may lag behind.
            var value = browser.evaluate("return window.location.href;");
            var location = URI.create(value instanceof String href ? href : browser.getUrl());
            if (WorkspaceHost.sameOrigin(webUrl, location)) return location;
        } catch (SWTException | IllegalArgumentException ignored) {
            // The workspace URL remains available if the engine has already left the page.
        }
        return webUrl;
    }

    private void createBrowser() {
        boolean edge = Platform.OS_WIN32.equals(Platform.getOS());
        browser = new Browser(content, edge ? SWT.EDGE : SWT.NONE);
        new BrowserFunction(browser, "aiClientEclipseWatchPointer", true, null) {
            @Override
            public Object function(Object[] arguments) {
                watchPointer(arguments.length == 1 && Boolean.TRUE.equals(arguments[0]));
                return null;
            }
        };
        new BrowserFunction(browser, "aiClientEclipseDropPaths", true, null) {
            @Override
            public Object function(Object[] arguments) {
                if (webUrl == null || !(LocalSelectionTransfer.getTransfer().getSelection()
                        instanceof IStructuredSelection selection)) return new Object[0];
                return Arrays.stream(selection.toArray()).limit(20)
                        .map(item -> Adapters.adapt(item, IResource.class))
                        .filter(resource -> resource != null && resource.isAccessible() && resource.getLocation() != null)
                        .map(resource -> resource.getLocation().toFile().toURI().toASCIIString())
                        .toArray();
            }
        };
        browser.addLocationListener(new LocationAdapter() {
            @Override
            public void changing(LocationEvent event) {
                var address = webUrl == null ? resumeUrl : webUrl;
                if (!event.top || address == null) return;
                final URI target;
                try {
                    target = URI.create(event.location);
                } catch (IllegalArgumentException invalidUrl) {
                    event.doit = false;
                    return;
                }
                if (WorkspaceHost.sameOrigin(address, target)) {
                    watchPointer(false);
                    return;
                }
                event.doit = false;
                var scheme = target.getScheme();
                if ("http".equalsIgnoreCase(scheme) || "https".equalsIgnoreCase(scheme) || "mailto".equalsIgnoreCase(scheme)) {
                    display.asyncExec(() -> Program.launch(target.toString()));
                }
            }
        });
    }

    private void watchPointer(boolean watch) {
        if (watch == watchingPointer) return;
        watchingPointer = watch;
        if (watch) pointerWasInside = isPointerInside();
        display.timerExec(watch ? POINTER_CHECK_INTERVAL_MS : -1, pointerCheck);
    }

    private boolean isPointerInside() {
        return browser.isVisible() && browser.getClientArea().contains(browser.toControl(display.getCursorLocation()));
    }

    private void checkPointer() {
        if (disposed || browser.isDisposed() || webUrl == null) {
            watchingPointer = false;
            return;
        }
        // The embedded engine can miss DOM exit events when the pointer moves into Eclipse chrome.
        boolean inside = isPointerInside();
        if (pointerWasInside && !inside) {
            watchingPointer = false;
            browser.execute("document.dispatchEvent(new Event('ai-client-eclipse-pointer-exit'));");
            return;
        }
        pointerWasInside = inside;
        display.timerExec(POINTER_CHECK_INTERVAL_MS, pointerCheck);
    }

    private void connectionFailed(Throwable error) {
        var detail = error.getMessage();
        var failure = "Could not open the AI Client workspace." + (detail == null ? "" : " " + detail);
        Activator.log(IStatus.WARNING, failure, error);
        showStatus(failure, true);
        if (resumeUrl != null) display.timerExec(RECOVERY_RETRY_MS, hostCheck);
    }

    private void showStatus(String text, boolean canRetry) {
        message.setText(text);
        retry.setVisible(canRetry);
        layout.topControl = status;
        status.layout();
        content.layout();
    }

    @Override
    public void setFocus() {
        if (browser != null && layout.topControl == browser) browser.setFocus();
        else if (retry.isVisible()) retry.setFocus();
        openWorkspace();
    }

    @Override
    public void dispose() {
        disposed = true;
        if (display != null && !display.isDisposed()) {
            display.timerExec(-1, hostCheck);
            watchPointer(false);
        }
        super.dispose();
    }
}
