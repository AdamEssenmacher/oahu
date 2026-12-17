package com.example.seambench.peered;

/** Holds the handler that the app's C# gives before it shows the screen. */
public final class Peered {
    private static PeeredHandler handler;

    private Peered() {
    }

    public static PeeredHandler getHandler() {
        return handler;
    }

    public static void setHandler(PeeredHandler value) {
        handler = value;
    }
}
