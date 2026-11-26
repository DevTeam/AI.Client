package org.devteam.ai.acp;

/**
 * One answer to a permission request.
 *
 * @param id   what the client sends back when the person picks it
 * @param name what the button says
 * @param kind {@code allow_once}, {@code allow_always}, {@code reject_once} or {@code reject_always}, a hint for the button's look
 */
public record PermissionOption(String id, String name, String kind) {

    public boolean allows() {
        return kind != null && kind.startsWith("allow");
    }
}
