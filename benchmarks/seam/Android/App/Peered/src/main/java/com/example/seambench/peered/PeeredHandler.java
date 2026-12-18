package com.example.seambench.peered;

/** What the driver calls in C#: the peered counterpart of each contract method, and the run's own calls. */
public interface PeeredHandler {
    void attach(PeeredModel model);

    void noop();

    void increment();

    void nextStatusByProperties();

    void nextStatusByCall();

    void nextRows();

    void nextDocument();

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

    void finished(String lines);
}
