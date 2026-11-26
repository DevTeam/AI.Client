package org.devteam.ai.ui;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;

import org.junit.jupiter.api.Test;

/**
 * Reading a diff the agent sent as text: both sides of the comparison it becomes, the file it names,
 * and what it does with the forms that show up in practice — a fence around it, a hunk of one line
 * with its count left out, a diff cut short.
 */
class UnifiedDiffTest {

    @Test
    void splitsAHunkIntoTheTextBeforeAndAfter() {
        var parsed = UnifiedDiff.parse("""
                --- a/src/Parser.cs
                +++ b/src/Parser.cs
                @@ -10,4 +10,5 @@
                 class Parser
                 {
                -    int Read() => 0;
                +    int Read() => 1;
                +    int Peek() => 2;
                 }
                """);

        assertEquals("src/Parser.cs", parsed.path());
        assertEquals("class Parser\n{\n    int Read() => 0;\n}\n", parsed.before());
        assertEquals("class Parser\n{\n    int Read() => 1;\n    int Peek() => 2;\n}\n", parsed.after());
        assertEquals(2, parsed.added());
        assertEquals(1, parsed.removed());
        assertFalse(parsed.isEmpty());
        assertFalse(parsed.truncated());
    }

    @Test
    void readsADiffThatCameInsideAFence() {
        var parsed = UnifiedDiff.parse("""
                Changed the parser:

                ```diff
                --- a/Parser.cs
                +++ b/Parser.cs
                @@ -1 +1 @@
                -old
                +new
                ```
                """);

        assertEquals("Parser.cs", parsed.path());
        assertEquals("old\n", parsed.before());
        assertEquals("new\n", parsed.after());
        assertEquals(1, parsed.added());
        assertEquals(1, parsed.removed());
    }

    @Test
    void countsAHunkOfOneLineWithoutItsCount() {
        var parsed = UnifiedDiff.parse("@@ -7 +9 @@\n keep\n-a\n+b\n");

        assertEquals(1, parsed.added());
        assertEquals(1, parsed.removed());
        assertEquals("keep\na\n", parsed.before());
        assertEquals("keep\nb\n", parsed.after());
    }

    @Test
    void aNewFileHasNothingBeforeIt() {
        var parsed = UnifiedDiff.parse("--- /dev/null\n+++ b/New.cs\n@@ -0,0 +1,2 @@\n+one\n+two\n");

        assertEquals("New.cs", parsed.path());
        assertEquals("", parsed.before());
        assertEquals("one\ntwo\n", parsed.after());
        assertEquals(2, parsed.added());
        assertEquals(0, parsed.removed());
    }

    @Test
    void aDiffCutShortIsMarkedAndKeepsWhatItCarried() {
        var parsed = UnifiedDiff.parse("+++ b/Big.cs\n@@ -1,3 +1,3 @@\n-a\n+b\n… the change is longer than the diff's cap\n");

        assertTrue(parsed.truncated());
        assertEquals("a\n", parsed.before());
        // The note of the cut is metadata of the diff, not a line of the file.
        assertEquals("b\n", parsed.after());
    }

    @Test
    void metadataOnlyIsNothingToCompare() {
        var parsed = UnifiedDiff.parse("index 4a1b2c3..5d6e7f8 100644\nBinary files a/logo.png and b/logo.png differ\n");

        assertNull(parsed.path());
        assertTrue(parsed.isEmpty());
    }

    @Test
    void takesEitherHeaderWhenOnlyOneIsThere() {
        assertEquals(List.of("New.cs"), UnifiedDiff.paths("--- /dev/null\n+++ b/New.cs\n"));
        assertEquals(List.of("Gone.cs"), UnifiedDiff.paths("--- a/Gone.cs\n+++ /dev/null\n"));
    }
}
