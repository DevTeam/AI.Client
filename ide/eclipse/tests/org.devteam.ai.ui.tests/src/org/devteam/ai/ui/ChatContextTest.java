package org.devteam.ai.ui;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;

import com.google.gson.JsonObject;

/**
 * What a context item becomes on the wire: the {@code file:} URI of a path with its line range, the block of
 * a selection, and the refusal to send an item that describes nothing.
 */
class ChatContextTest {

    @Test
    void aWindowsPathBecomesAFileUriEveryParserAgreesOn() {
        assertEquals("file:///C:/Projects/App/src/Parser.cs",
                ChatContext.uri("C:\\Projects\\App\\src\\Parser.cs", null, null));
    }

    @Test
    void aLineComesAsTheFragmentTheAgentReads() {
        assertEquals("file:///C:/App/Parser.cs#L12", ChatContext.uri("C:\\App\\Parser.cs", 12, null));
        // A range keeps the protocol's own spelling: L12-L40, never a bare dash after the number.
        assertEquals("file:///C:/App/Parser.cs#L12-L40", ChatContext.uri("C:\\App\\Parser.cs", 12, 40));
        // One line named as both ends is still one line.
        assertEquals("file:///C:/App/Parser.cs#L12", ChatContext.uri("C:\\App\\Parser.cs", 12, 12));
    }

    @Test
    void aUnixPathKeepsItsOwnShape() {
        assertEquals("file:///home/dev/Parser.cs", ChatContext.uri("/home/dev/Parser.cs", null, null));
    }

    @Test
    void whatAUriCannotCarryIsEscaped() {
        // A space, a fragment marker and a query marker would each change the meaning of the URI; a
        // non-ASCII character is escaped byte by byte, because that is what a URI holds.
        assertEquals("file:///C:/My%20App/a%23b%3Fc.cs", ChatContext.uri("C:\\My App\\a#b?c.cs", null, null));
        assertEquals("file:///C:/App/%D0%A4%D0%B0%D0%B9%D0%BB.cs", ChatContext.uri("C:\\App\\Файл.cs", null, null));
    }

    @Test
    void aFileIsSentAsALinkTheAgentReadsItself() {
        var item = ChatContext.link("Parser.cs", "C:\\App\\Parser.cs", 12, 40);
        assertEquals("link", item.get("kind").getAsString());
        assertEquals("Parser.cs", item.get("name").getAsString());
        assertEquals(12, item.get("line").getAsInt());
        assertEquals(40, item.get("endLine").getAsInt());

        var block = ChatContext.block(item, true);
        assertEquals("resource_link", block.get("type").getAsString());
        assertEquals("file:///C:/App/Parser.cs#L12-L40", block.get("uri").getAsString());
        assertEquals("Parser.cs", block.get("name").getAsString());
    }

    @Test
    void aFileWithoutALineIsSentWithoutAFragment() {
        var block = ChatContext.block(ChatContext.link("App", "C:\\App", null, null), true);

        assertEquals("resource_link", block.get("type").getAsString());
        assertEquals("file:///C:/App", block.get("uri").getAsString());
    }

    @Test
    void aSelectionIsSentAsItsTextBecauseTheFileMayHaveChanged() {
        var item = ChatContext.selection("Parser.cs", "C:\\App\\Parser.cs", 7, "int Read() => 0;");
        assertEquals("selection", item.get("kind").getAsString());

        var block = ChatContext.block(item, true);
        assertEquals("resource", block.get("type").getAsString());
        var resource = block.getAsJsonObject("resource");
        assertEquals("file:///C:/App/Parser.cs", resource.get("uri").getAsString());
        assertEquals("text/plain", resource.get("mimeType").getAsString());
        // The text the person was looking at, not whatever is on disk by the time it is sent.
        assertEquals("int Read() => 0;", resource.get("text").getAsString());
    }

    @Test
    void anItemThatDescribesNothingIsNotSent() {
        assertNull(ChatContext.block(null, true));
        assertNull(ChatContext.block(new JsonObject(), true));
        // A selection without its text, and a link without its URI, are items the agent cannot use.
        var selection = new JsonObject();
        selection.addProperty("kind", "selection");
        selection.addProperty("path", "C:\\App\\Parser.cs");
        assertNull(ChatContext.block(selection, true));

        var link = new JsonObject();
        link.addProperty("kind", "link");
        assertNull(ChatContext.block(link, true));
    }

    @Test
    void aLinkWithoutANameFallsBackToItsUri() {
        var item = new JsonObject();
        item.addProperty("kind", "link");
        item.addProperty("uri", "file:///C:/App/Parser.cs");

        var block = ChatContext.block(item, true);
        assertEquals("file:///C:/App/Parser.cs", block.get("name").getAsString());
    }

    @Test
    void aDirectoryIsOneItemTheAgentListsItself() {
        var block = ChatContext.block(ChatContext.link("src", "C:\\App\\src", null, null), true);

        assertEquals("resource_link", block.get("type").getAsString());
        // No line range: a directory is read as a whole, which is one item rather than one per file.
        assertTrue(block.get("uri").getAsString().endsWith("/src"));
    }
}
