package org.devteam.ai.ui;

import java.net.URI;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.ExecutionException;

import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.Platform;
import org.eclipse.swt.SWT;
import org.eclipse.swt.SWTError;
import org.eclipse.swt.browser.Browser;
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
    private Composite content;
    private Display display;
    private StackLayout layout;
    private Composite status;
    private Label message;
    private Button retry;
    private Browser browser;
    private URI webUrl;
    private boolean connecting;

    @Override
    public void createPartControl(Composite parent) {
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
        if (content == null || content.isDisposed() || connecting || webUrl != null) return;
        var workspaceRoot = WorkspaceLocation.root();
        connecting = true;
        showStatus("Opening AI Client…", false);

        var executable = AgentPreferences.hostExecutable();
        var servers = new JsonArray();
        var workmate = WorkmateServers.entry();
        if (workmate != null) servers.add(workmate);
        CompletableFuture.supplyAsync(() -> {
            try {
                return WorkspaceHost.open(executable, workspaceRoot, servers);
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
        if (content.isDisposed()) return;
        connecting = false;
        if (error == null) {
            try {
                if (browser == null) createBrowser();
                webUrl = url;
                if (!browser.setUrl(url.toString())) {
                    throw new IllegalStateException("The embedded browser could not open the Host.");
                }
                layout.topControl = browser;
                content.layout();
            } catch (SWTError | IllegalStateException openError) {
                webUrl = null;
                connectionFailed(openError);
            }
        } else {
            connectionFailed(error instanceof CompletionException && error.getCause() != null ? error.getCause() : error);
        }
    }

    private void createBrowser() {
        browser = new Browser(content, Platform.OS_WIN32.equals(Platform.getOS()) ? SWT.EDGE : SWT.NONE);
        browser.addLocationListener(new LocationAdapter() {
            @Override
            public void changing(LocationEvent event) {
                if (!event.top || webUrl == null) return;
                final URI target;
                try {
                    target = URI.create(event.location);
                } catch (IllegalArgumentException invalidUrl) {
                    event.doit = false;
                    return;
                }
                if (webUrl.getScheme().equalsIgnoreCase(target.getScheme())
                        && webUrl.getAuthority().equalsIgnoreCase(target.getAuthority())) return;
                event.doit = false;
                var scheme = target.getScheme();
                if ("http".equalsIgnoreCase(scheme) || "https".equalsIgnoreCase(scheme) || "mailto".equalsIgnoreCase(scheme)) {
                    display.asyncExec(() -> Program.launch(target.toString()));
                }
            }
        });
    }

    private void connectionFailed(Throwable error) {
        var detail = error.getMessage();
        var failure = "Could not open the AI Client workspace." + (detail == null ? "" : " " + detail);
        Activator.log(IStatus.WARNING, failure, error);
        showStatus(failure, true);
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
}
