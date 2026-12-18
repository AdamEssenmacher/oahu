package com.example.seambench.peered;

/** What the driver calls in C#: the peered counterpart of each contract method, and the run's own calls. */
public interface PeeredHandler {
    void attach(PeeredModel model);

    void noop();

    void increment();

    void nextStatusByProperties();

    void nextStatusByCall();

    void nextRows();

    /** As nextRows, but leaves each row's peer to the collectors, as code that disposes nothing does. */
    void nextRowsKept();

    void nextDocument();

    void nextBlob();

    /**
     * The fields of one of the two statuses as C# holds them, a line each: the title, the count, 1 or 0 for busy, and
     * the progress.
     */
    String expectedStatus(int index);

    /**
     * The message Oahu's exporter sent when the stream was subscribed, from an exporter of the split's own that
     * nothing native is connected to.
     */
    byte[] splitReplay(int stream);

    /** Runs the member once on the split's exporter and gives the message it sent. */
    byte[] splitMessage(int member);

    /** Runs the member on the split's exporter that many times and gives the nanoseconds C# took. */
    long splitTime(int member, int count);

    /** Collects on the managed side. */
    void settle();

    /** The managed collections so far. */
    int collections();

    /** Starts a count of what the managed side allocates and collects, and of the global references it holds. */
    void memoryStart();

    /** Notes the global references the managed side holds now, for the count's highest. */
    void memorySample();

    /** Ends the count and gives its figures, each a name and a value, with a semicolon between one and the next. */
    String memoryEnd();

    /** The JNI global references the managed side holds now. */
    int globalReferences();

    void finished(String lines);
}
