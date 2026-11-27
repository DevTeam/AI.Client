package org.devteam.ai.ui;

import static org.junit.jupiter.api.Assertions.assertEquals;

import java.net.URI;

import org.junit.jupiter.api.Test;

class WorkspaceHostTest {
    private static final String MAIN = "5b9a13b0-0a53-4f82-b117-51cabceeaf85";
    private static final String OTHER = "7c95f9f4-80c5-42b9-903f-074758dc7147";
    private static final String CHAT = "f19abcc2-66fa-43bd-9e80-523ec82ab488";
    private static final String BRANCH = "28dde983-3e05-4beb-b0bc-07e05b066ade";
    private static final URI REPLACEMENT = URI.create("http://127.0.0.1:52089/?mainProjectId=" + MAIN + "&project=" + MAIN);

    @Test
    void restoresTheSelectedChatAndBranchOnTheReplacementHost() {
        var selection = "?mainProjectId=" + MAIN + "&project=" + OTHER + "&chat=" + CHAT + "&branch=" + BRANCH;
        var previous = URI.create("http://127.0.0.1:52173/" + selection);

        assertEquals(REPLACEMENT.resolve("/" + selection), WorkspaceHost.restoreLocation(REPLACEMENT, previous));
    }

    @Test
    void opensTheWorkspaceHomeIfItsProjectChanged() {
        var previous = URI.create("http://127.0.0.1:52173/?mainProjectId=" + OTHER + "&project=" + OTHER + "&chat=" + CHAT);

        assertEquals(REPLACEMENT, WorkspaceHost.restoreLocation(REPLACEMENT, previous));
    }
}
