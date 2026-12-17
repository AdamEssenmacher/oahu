package com.example.seambench.peered;

/** A row as a native object. C# makes one for each row it gives the model. */
public final class PeeredRow {
    public final String key;
    public final String text;
    public final boolean done;

    public PeeredRow(String key, String text, boolean done) {
        this.key = key;
        this.text = text;
        this.done = done;
    }
}
