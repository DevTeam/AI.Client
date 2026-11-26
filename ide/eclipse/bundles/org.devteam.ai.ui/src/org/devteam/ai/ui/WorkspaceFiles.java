package org.devteam.ai.ui;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;

import org.eclipse.compare.CompareConfiguration;
import org.eclipse.compare.CompareEditorInput;
import org.eclipse.compare.CompareUI;
import org.eclipse.compare.IEncodedStreamContentAccessor;
import org.eclipse.compare.ITypedElement;
import org.eclipse.compare.structuremergeviewer.DiffNode;
import org.eclipse.core.filesystem.EFS;
import org.eclipse.core.filesystem.IFileStore;
import org.eclipse.core.resources.IFile;
import org.eclipse.core.resources.ResourcesPlugin;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.IStatus;
import org.eclipse.jface.text.BadLocationException;
import org.eclipse.jface.text.IDocument;
import org.eclipse.swt.graphics.Image;
import org.eclipse.ui.IEditorPart;
import org.eclipse.ui.IWorkbenchPage;
import org.eclipse.ui.PartInitException;
import org.eclipse.ui.PlatformUI;
import org.eclipse.ui.browser.IWebBrowser;
import org.eclipse.ui.browser.IWorkbenchBrowserSupport;
import org.eclipse.ui.editors.text.TextEditor;
import org.eclipse.ui.ide.IDE;
import org.eclipse.ui.texteditor.ITextEditor;

/**
 * Opens what a tool call touched: the file at the line it names, and the change it made as a
 * comparison of the file before and after.
 *
 * <p>Both are what a person expects of a chat in an IDE — the answer says "changed Parser.cs", and
 * clicking it goes there instead of asking them to find the file themselves. Files inside the
 * workspace open as workspace files, so their editors stay in step with the builders; a path outside
 * it opens through the local file system, read-only as Eclipse treats such a file.
 */
final class WorkspaceFiles {

    private WorkspaceFiles() {
    }

    /**
     * Opens a file and, when a line is given, puts the caret on it.
     *
     * @return whether an editor was opened; a path that no longer exists is not an error to report,
     *     it is a file the agent removed
     */
    static boolean open(IWorkbenchPage page, String path, Integer line) {
        if (page == null || path == null || path.isBlank()) return false;
        var file = new File(path);
        if (!file.isAbsolute() || !file.exists()) return false;
        var inWorkspace = workspaceFile(file);
        try {
            IEditorPart editor = inWorkspace != null && inWorkspace.exists()
                    ? IDE.openEditor(page, inWorkspace, true)
                    : IDE.openEditorOnFileStore(page, externalStore(file));
            selectLine(editor, line);
            return editor != null;
        } catch (PartInitException | RuntimeException error) {
            Activator.log(IStatus.ERROR, "The file " + path + " could not be opened.", error);
            return false;
        }
    }

    /**
     * Shows a diff of one file in the compare editor: the text before the change on the left, the
     * text after it on the right.
     *
     * @return whether a comparison was opened: a diff with nothing in it opens nothing
     */
    static boolean compare(IWorkbenchPage page, String path, String diff) {
        if (page == null || diff == null || diff.isBlank()) return false;
        var parsed = UnifiedDiff.parse(diff);
        if (parsed.isEmpty()) return false;
        var name = parsed.path() != null ? parsed.path() : path != null ? path : "The file";
        var input = new DiffInput(name, parsed);
        try {
            // Opened in the workbench the view lives in, on its UI thread, and folded over the
            // existing comparison of the same file: a turn that changed one file ten times would
            // otherwise leave ten editors behind.
            CompareUI.openCompareEditor(input, true);
            return true;
        } catch (RuntimeException error) {
            Activator.log(IStatus.ERROR, "The change of " + name + " could not be compared.", error);
            return false;
        }
    }

    /**
     * Opens a URL in the IDE's own browser, so the page appears inside the workbench rather than as
     * another window of the system browser. A URL that is null or not one this platform accepts opens
     * nothing: the action is disabled until there is a page to show.
     */
    static boolean openInBrowser(String url) {
        if (url == null || url.isBlank()) return false;
        try {
            var support = PlatformUI.getWorkbench().getBrowserSupport();
            // A fixed id for the one page of the plugin, so a second click brings it forward instead of
            // opening another tab, and the editor area keeps it inside the workbench's layout.
            IWebBrowser browser = support.createBrowser(IWorkbenchBrowserSupport.AS_EDITOR,
                    "org.devteam.ai.ui.client", "AI Client", "The chat in AI Client's own window");
            browser.openURL(java.net.URI.create(url).toURL());
            return true;
        } catch (java.io.IOException | PartInitException | IllegalArgumentException error) {
            Activator.log(IStatus.ERROR, "The page " + url + " could not be opened.", error);
            return false;
        }
    }

    /** A workspace file for a path on disk, or null when the path is outside the workspace. */
    private static IFile workspaceFile(File file) {
        if (!file.isAbsolute()) return null;
        var found = ResourcesPlugin.getWorkspace().getRoot().findFilesForLocationURI(file.toURI());
        return found.length == 0 ? null : found[0];
    }

    private static IFileStore externalStore(File file) {
        return EFS.getLocalFileSystem().fromLocalFile(file);
    }

    /** Puts the caret on a line of a text editor; a line the file no longer has leaves it at the top. */
    private static void selectLine(IEditorPart editor, Integer line) {
        if (!(editor instanceof ITextEditor text) || line == null || line < 1) return;
        // A file opened in an editor Eclipse does not treat as text — an image, an archive — has no
        // lines to go to.
        if (editor instanceof TextEditor plain && plain.getDocumentProvider() == null) return;
        var provider = text.getDocumentProvider();
        if (provider == null) return;
        IDocument document;
        try {
            document = provider.getDocument(editor.getEditorInput());
        } catch (RuntimeException error) {
            return;
        }
        if (document == null || line > document.getNumberOfLines()) return;
        try {
            var offset = document.getLineOffset(line - 1);
            text.selectAndReveal(offset, 0);
        } catch (BadLocationException | RuntimeException error) {
            // The file changed after the agent wrote it, so the line may no longer be there.
            Activator.log(IStatus.WARNING, "The line " + line + " could not be shown.", error);
        }
    }

    /** The two sides of a diff as text, with no file behind them: the comparison is read, not saved. */
    private static final class DiffInput extends CompareEditorInput {

        private final String name;
        private final UnifiedDiff.Parsed diff;

        DiffInput(String name, UnifiedDiff.Parsed diff) {
            super(new CompareConfiguration());
            this.name = name;
            this.diff = diff;
            var configuration = getCompareConfiguration();
            configuration.setLeftLabel("Before the change");
            configuration.setRightLabel("After the change");
            // Nothing here can be edited or saved, so the editor is opened as a view of the change.
            configuration.setLeftEditable(false);
            configuration.setRightEditable(false);
        }

        @Override
        public String getTitle() {
            // A diff the agent cut short says so here, where a person wondering why the file ends
            // early will look.
            return diff.truncated() ? name + " — the change is longer than the agent sent" : name;
        }

        @Override
        protected Object prepareInput(IProgressMonitor monitor) {
            setDirty(false);
            return new DiffNode(new Side(shortName(name), diff.before()), new Side(shortName(name), diff.after()));
        }

        /** The last segment of a path: a compare editor names its sides briefly. */
        private static String shortName(String path) {
            var cut = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\'));
            return cut < 0 ? path : path.substring(cut + 1);
        }
    }

    /** One side of a comparison: text that is known only in memory. */
    private static final class Side implements ITypedElement, IEncodedStreamContentAccessor {

        private final String name;
        private final String text;

        Side(String name, String text) {
            this.name = name;
            this.text = text;
        }

        @Override
        public String getName() {
            return name;
        }

        @Override
        public Image getImage() {
            return null;
        }

        @Override
        public String getType() {
            return ITypedElement.TEXT_TYPE;
        }

        @Override
        public InputStream getContents() {
            return new ByteArrayInputStream(text.getBytes(StandardCharsets.UTF_8));
        }

        @Override
        public String getCharset() {
            return StandardCharsets.UTF_8.name();
        }
    }
}
