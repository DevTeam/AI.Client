package org.devteam.ai.ui;

import org.devteam.ai.acp.AcpClient;

import com.google.gson.JsonObject;

/**
 * Something the person added to a message besides its text: a file, a directory, or the selection of an
 * editor. The page draws it above the composer and sends it back with the message, which turns it into the
 * ACP content block it describes.
 *
 * <p>Everything that goes on the wire is decided here, so a context item never becomes a block the agent
 * does not know and never names a path with text the protocol cannot carry.
 */
final class ChatContext {

    /** A whole file or directory, sent as {@code resource_link}: the agent reads it itself. */
    static final String LINK = "link";

    /** The selection of an editor, sent as an embedded {@code resource}: the text as it is in the editor. */
    static final String SELECTION = "selection";

    private ChatContext() {
    }

    /**
     * A file or directory the agent reads when the message is sent, from {@code line} to {@code endLine}
     * when those name a range of it.
     */
    static JsonObject link(String name, String path, Integer line, Integer endLine) {
        var item = new JsonObject();
        item.addProperty("kind", LINK);
        item.addProperty("name", name);
        item.addProperty("uri", uri(path, line, endLine));
        item.addProperty("path", path);
        if (line != null) item.addProperty("line", line);
        if (endLine != null) item.addProperty("endLine", endLine);
        return item;
    }

    /**
     * The text of the editor's selection: it is sent as it is, because the file on disk may already be
     * different from what the person is looking at.
     */
    static JsonObject selection(String name, String path, int line, String text) {
        var item = new JsonObject();
        item.addProperty("kind", SELECTION);
        item.addProperty("name", name);
        item.addProperty("path", path);
        item.addProperty("line", line);
        item.addProperty("text", text);
        return item;
    }

    /**
     * The {@code file:} URI of a path, with the line range as the fragment the agent reads:
     * {@code #L12}, {@code #L12-L40}. A Windows path becomes {@code file:///C:/...}, which every URI parser
     * agrees on.
     */
    static String uri(String path, Integer line, Integer endLine) {
        var normalized = path.replace('\\', '/');
        var uri = "file:///" + encode(normalized.startsWith("/") ? normalized.substring(1) : normalized);
        if (line == null) return uri;
        return uri + "#L" + line + (endLine != null && endLine > line ? "-L" + endLine : "");
    }

    /** The ACP content block of an item the page sent back; null when it does not describe one. */
    static JsonObject block(JsonObject item, boolean embeddedContext) {
        if (item == null || string(item, "kind") == null) return null;
        if (SELECTION.equals(string(item, "kind"))) {
            var path = string(item, "path");
            var text = string(item, "text");
            if (path == null || text == null) return null;
            if (!embeddedContext) {
                var line = item.get("line");
                return AcpClient.text("Selection from " + path + (line == null ? "" : ":" + line) + "\n\n" + text);
            }
            var resource = new JsonObject();
            resource.addProperty("uri", uri(path, null, null));
            resource.addProperty("mimeType", "text/plain");
            resource.addProperty("text", text);
            var block = new JsonObject();
            block.addProperty("type", "resource");
            block.add("resource", resource);
            return block;
        }
        var uri = string(item, "uri");
        var name = string(item, "name");
        if (uri == null) return null;
        return AcpClient.resourceLink(uri, name == null ? uri : name);
    }

    private static String string(JsonObject item, String property) {
        return item != null && item.has(property) && item.get(property).isJsonPrimitive() ? item.get(property).getAsString() : null;
    }

    /**
     * Escapes what a URI cannot carry literally, keeping the separators and the drive colon. A character
     * outside ASCII is escaped byte by byte, because that is what a URI holds; a character beyond the
     * basic plane is one code point and must not be escaped as two halves.
     */
    private static String encode(String path) {
        var result = new StringBuilder();
        for (var offset = 0; offset < path.length(); ) {
            var codePoint = path.codePointAt(offset);
            offset += Character.charCount(codePoint);
            if (codePoint == ' ' || codePoint == '#' || codePoint == '?' || codePoint == '%' || codePoint > 127) {
                for (var value : new String(Character.toChars(codePoint)).getBytes(java.nio.charset.StandardCharsets.UTF_8)) {
                    result.append('%').append(String.format("%02X", value & 0xFF));
                }
            } else {
                result.appendCodePoint(codePoint);
            }
        }
        return result.toString();
    }
}
