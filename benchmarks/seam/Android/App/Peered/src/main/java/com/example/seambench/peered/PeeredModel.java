package com.example.seambench.peered;

/** The native model as C# sees it, which C# changes through its peer, a member at a time. */
public interface PeeredModel {
    void setCount(int value);

    void setTitle(String value);

    void setStatusCount(int value);

    void setBusy(boolean value);

    void setProgress(double value);

    void setStatus(String title, int count, boolean busy, double progress);

    void setRows(PeeredRow[] rows);

    void setDocument(String value);

    void setBlob(byte[] value);
}
