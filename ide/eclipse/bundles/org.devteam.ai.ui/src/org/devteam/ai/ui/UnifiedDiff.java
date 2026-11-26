package org.devteam.ai.ui;

import java.util.ArrayList;
import java.util.List;

/**
 * A unified diff as the two texts a compare editor shows: what the file was and what it is now.
 *
 * <p>The diff arrives as text from the agent, so it is read defensively. A hunk header this cannot
 * read keeps the previous numbering, an unrecognised line becomes context, and a truncated diff —
 * the agent cuts long ones — still gives both sides what it did carry. Nothing here throws on bad
 * input: a malformed diff must not be able to cost the view its answer.
 *
 * <p>The sides hold the hunks only, not the whole file: an unchanged stretch between two hunks is
 * left out, because the agent does not send it.
 */
final class UnifiedDiff {

    /** The paths both sides use for a hunk; {@code /dev/null} for a file that did not exist. */
    private static final String DEV_NULL = "/dev/null";

    private UnifiedDiff() {
    }

    /**
     * @param path the file the diff is about, without the {@code a/} or {@code b/} prefix; null when
     *     no header named one
     * @param before the text before the change, the hunks one after another
     * @param after the text after the change
     * @param added lines the diff adds; {@code -1} when no header carried a count
     * @param removed lines the diff removes
     * @param truncated whether the diff itself says it was cut short
     */
    record Parsed(String path, String before, String after, int added, int removed, boolean truncated) {

        /** Whether there is anything to compare: a diff of metadata only is not worth an editor. */
        boolean isEmpty() {
            return before.isEmpty() && after.isEmpty();
        }
    }

    static Parsed parse(String diff) {
        var path = (String) null;
        var before = new StringBuilder();
        var after = new StringBuilder();
        var added = 0;
        var removed = 0;
        var truncated = false;
        var inHunk = false;

        // Not split("\n", -1): the newline that ends the text would become a line of the file.
        for (var line : text(diff).split("\n")) {
            var plain = line.endsWith("\r") ? line.substring(0, line.length() - 1) : line;
            // A three-backtick fence around the diff is part of the message, not of the diff.
            if (plain.startsWith("```")) continue;
            if (plain.equals("\\ No newline at end of file")) continue;
            // A cut is marked inside the hunk, where the lines the agent did not send would be.
            if (plain.startsWith("…") || plain.startsWith("...")) {
                truncated = true;
                continue;
            }

            if (plain.startsWith("--- ") || plain.startsWith("+++ ")) {
                var named = name(plain.substring(4));
                if (named == null) continue;
                if (path == null) path = named;
                inHunk = false;
                continue;
            }

            if (plain.startsWith("@@")) {
                inHunk = true;
                continue;
            }

            if (!inHunk) {
                // Before the first hunk the lines are the diff's own metadata (index, mode, similarity).
                if (plain.contains("truncated")) truncated = true;
                continue;
            }

            if (plain.startsWith("+")) {
                after.append(plain, 1, plain.length()).append('\n');
                added++;
            } else if (plain.startsWith("-")) {
                before.append(plain, 1, plain.length()).append('\n');
                removed++;
            } else {
                // A context line starts with a space; some agents leave the space out.
                var body = plain.startsWith(" ") ? plain.substring(1) : plain;
                before.append(body).append('\n');
                after.append(body).append('\n');
            }
        }

        return new Parsed(path, before.toString(), after.toString(), added, removed, truncated);
    }

    /** The paths of a diff's two header lines, in the order they appear, without a/{@code b/}. */
    static List<String> paths(String diff) {
        var paths = new ArrayList<String>();
        for (var line : text(diff).split("\n")) {
            if (!line.startsWith("--- ") && !line.startsWith("+++ ")) continue;
            var named = name(line.substring(4));
            if (named != null && !paths.contains(named)) paths.add(named);
        }
        return paths;
    }

    /** A header's path as it is on disk: the {@code a/} prefix and a trailing tab are not part of it. */
    private static String name(String header) {
        var value = header.trim();
        var tab = value.indexOf('\t');
        if (tab >= 0) value = value.substring(0, tab).trim();
        if (value.length() >= 2 && (value.startsWith("a/") || value.startsWith("b/"))) value = value.substring(2);
        if (value.equals(DEV_NULL) || value.isEmpty()) return null;
        return value;
    }

    /**
     * The text of a diff that came inside a message, without the fence or the prose around it: only
     * the diff itself is handed to the comparison.
     */
    private static String text(String diff) {
        if (diff == null) return "";
        var fence = diff.indexOf("```diff");
        if (fence < 0) return diff;
        var start = diff.indexOf('\n', fence);
        if (start < 0) return "";
        var end = diff.indexOf("```", start);
        return end < 0 ? diff.substring(start) : diff.substring(start, end);
    }
}
