package org.devteam.ai.workmate;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;

/**
 * Workmate's server as the plugin reads it: every way a workbench can be configured, and what the session is
 * given in each. Nothing here needs Workmate or a running workbench, which is why the reading of the stores
 * and the rules about them are apart.
 */
class WorkmateServerTest {

    @Test
    void aServerThatIsOnWithATokenIsOffered() {
        var server = server(true, true, 7425, "secret");

        assertNull(server.problem());
        assertTrue(server.isEnabled());
        assertEquals("http://127.0.0.1:7425/mcp", server.url());
        assertEquals("secret", server.token());
    }

    @Test
    void aServerThatIsOffIsNotOfferedAndSaysWhy() {
        var server = server(true, false, 7425, "secret");

        assertNull(WorkmateServerEntry.of(server), "A switched-off server was passed to the agent.");
        assertTrue(server.problem().contains("switched off"), server.problem());
    }

    @Test
    void aWorkmateThatIsNotInstalledSaysSoInItsOwnWords() {
        var server = server(false, true, 7425, "secret");

        assertNull(WorkmateServerEntry.of(server));
        assertTrue(server.problem().contains("not installed"), server.problem());
    }

    @Test
    void aServerWithoutATokenIsNotOfferedBecauseItsCallsWouldFail() {
        var server = server(true, true, 7425, null);

        assertNull(WorkmateServerEntry.of(server));
        assertTrue(server.problem().contains("no token"), server.problem());
    }

    @Test
    void aBlankTokenIsTheSameAsNoToken() {
        // The secure store can hold an empty value after a person cleared the field.
        var server = server(true, true, 7425, "   ");

        assertNull(server.token());
        assertNull(WorkmateServerEntry.of(server));
    }

    @Test
    void thePortIsTheOneWorkmateWasGiven() {
        assertEquals("http://127.0.0.1:9000/mcp", server(true, true, 9000, "secret").url());
    }

    @Test
    void aPortOutsideTheRangeFallsBackToTheDefault() {
        // A port of 0 asks for any free one, which no client can be told in advance, and one above 65535
        // cannot be listened on at all.
        assertEquals("http://127.0.0.1:7425/mcp", server(true, true, 0, "x").url());
        assertEquals("http://127.0.0.1:7425/mcp", server(true, true, 70000, "x").url());
    }

    @Test
    void aPortThatIsNotSetAtAllIsTheDefault() {
        var server = WorkmateServer.read(true, settings(true, null), () -> "x");

        assertEquals("http://127.0.0.1:7425/mcp", server.url());
    }

    @Test
    void aWorkmateWithNoSettingsAtAllIsSimplyOff() {
        // The node of a bundle that has never written its settings, and a secure store nobody unlocked.
        var server = WorkmateServer.read(true, null, null);

        assertFalse(server.isEnabled());
        assertEquals("http://127.0.0.1:7425/mcp", server.url());
        assertNull(server.token());
        assertNull(WorkmateServerEntry.of(server));
    }

    @Test
    void aSettingThatCannotBeReadIsTheDefaultRatherThanAFailure() {
        WorkmateServer.Settings broken = new WorkmateServer.Settings() {
            @Override
            public boolean isEnabled() {
                throw new IllegalStateException("malformed");
            }

            @Override
            public Integer port() {
                throw new IllegalStateException("malformed");
            }
        };
        WorkmateServer.Tokens unreadable = () -> {
            throw new IllegalStateException("The secure store needs a password.");
        };

        var server = WorkmateServer.read(true, broken, unreadable);

        assertFalse(server.isEnabled());
        assertEquals("http://127.0.0.1:7425/mcp", server.url());
        assertNull(server.token());
    }

    @Test
    void theEntryCarriesTheAddressAndABearerTokenOnly() {
        var entry = WorkmateServerEntry.of(server(true, true, 7425, "secret"));

        assertEquals("edt", entry.get("name").getAsString());
        assertEquals("http", entry.get("type").getAsString());
        assertEquals("http://127.0.0.1:7425/mcp", entry.get("url").getAsString());
        var headers = entry.getAsJsonArray("headers");
        assertEquals(1, headers.size(), headers.toString());
        assertEquals("Authorization", headers.get(0).getAsJsonObject().get("name").getAsString());
        // The scheme the agent understands: any other header is logged and dropped, and the call would go
        // out unauthenticated.
        assertEquals("Bearer secret", headers.get(0).getAsJsonObject().get("value").getAsString());
    }

    /** A server the test configures directly, as {@link WorkmateServer#read} would from the workbench. */
    private static WorkmateServer server(boolean installed, boolean enabled, Integer port, String token) {
        return WorkmateServer.read(installed, settings(enabled, port), () -> token);
    }

    private static WorkmateServer.Settings settings(boolean enabled, Integer port) {
        return new WorkmateServer.Settings() {
            @Override
            public boolean isEnabled() {
                return enabled;
            }

            @Override
            public Integer port() {
                return port;
            }
        };
    }
}
