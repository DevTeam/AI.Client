package org.devteam.ai.acp;

/** An error a JSON-RPC request was answered with, or one a handler answers a request with. */
public final class JsonRpcError extends Exception {
    private static final long serialVersionUID = 1L;

    public static final int METHOD_NOT_FOUND = -32601;
    public static final int INVALID_PARAMS = -32602;
    public static final int INTERNAL_ERROR = -32603;

    private final int code;

    public JsonRpcError(int code, String message) {
        super(message);
        this.code = code;
    }

    public int code() {
        return code;
    }
}
