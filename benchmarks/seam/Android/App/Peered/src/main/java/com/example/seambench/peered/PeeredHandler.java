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

    /** Collects on the managed side. */
    void settle();

    /** The managed collections so far. */
    int collections();

    void finished(String lines);
}
