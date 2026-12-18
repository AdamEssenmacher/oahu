using Foundation;
using ObjCRuntime;

namespace SeamBench.Peered;

/// <summary>A row as a native object, which C# makes one of for each row it gives the model.</summary>
[BaseType(typeof(NSObject), Name = "OAHUBenchPeeredRow")]
[DisableDefaultCtor]
interface PeeredRow
{
    [Export("initWithKey:text:done:")]
    NativeHandle Constructor(string key, string text, bool done);
}

/// <summary>The native model that C# changes through its peer, a member at a time.</summary>
[BaseType(typeof(NSObject), Name = "OAHUBenchPeeredModel")]
[DisableDefaultCtor]
interface PeeredModel
{
    [Export("count")]
    nint Count { get; set; }

    [Export("title")]
    string Title { get; set; }

    [Export("statusCount")]
    nint StatusCount { get; set; }

    [Export("busy")]
    bool Busy { get; set; }

    [Export("progress")]
    double Progress { get; set; }

    [Export("setStatusWithTitle:count:busy:progress:")]
    void SetStatus(string title, nint count, bool busy, double progress);

    [Export("rows", ArgumentSemantic.Copy)]
    PeeredRow[] Rows { get; set; }

    [Export("document")]
    string Document { get; set; }

    [Export("blob", ArgumentSemantic.Copy)]
    NSData Blob { get; set; }
}

/// <summary>What the native driver calls in C#: the peered counterpart of each contract method, and the run's own calls.</summary>
[Protocol(Name = "OAHUBenchPeeredHandler"), Model]
[BaseType(typeof(NSObject))]
interface PeeredHandler
{
    [Abstract, Export("attachModel:")]
    void Attach(PeeredModel model);

    [Abstract, Export("noop")]
    void Noop();

    [Abstract, Export("increment")]
    void Increment();

    [Abstract, Export("nextStatusByProperties")]
    void NextStatusByProperties();

    [Abstract, Export("nextStatusByCall")]
    void NextStatusByCall();

    [Abstract, Export("nextRows")]
    void NextRows();

    [Abstract, Export("nextRowsKept")]
    void NextRowsKept();

    [Abstract, Export("nextDocument")]
    void NextDocument();

    [Abstract, Export("nextBlob")]
    void NextBlob();

    [Abstract, Export("expectedStatus:")]
    string ExpectedStatus(nint index);

    [Abstract, Export("settle")]
    void Settle();

    [Abstract, Export("collections")]
    nint Collections();

    [Abstract, Export("memoryStart")]
    void MemoryStart();

    [Abstract, Export("memoryEnd")]
    string MemoryEnd();

    [Abstract, Export("finishedWithLines:")]
    void Finished(string lines);
}

/// <summary>The native driver, which is given the handler before the screen that runs it is shown.</summary>
[BaseType(typeof(NSObject), Name = "OAHUBenchDriver")]
[DisableDefaultCtor]
interface BenchDriver
{
    [Static, Export("setHandler:")]
    void SetHandler(PeeredHandler handler);
}
