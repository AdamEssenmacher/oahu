using System.Runtime.InteropServices;
using AdamE.Oahu;
using Foundation;
using SeamBench.Peered;
using UIKit;

namespace SeamBench;

/// <summary>
/// Shows the benchmark's screen, whose Swift driver times each case over the Oahu model and over the peered handler,
/// and prints the driver's result when it is done. run-ios.sh reads the lines from the app's console.
/// </summary>
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    private PeeredBenchHandler? _handler;

    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        OahuScreens.Initialize(new OahuHostOptions
        {
            OnFailure = failure => Finish("fail,host," + Line(failure.ContractName + "." + failure.MemberName + ": " + failure.Exception)),
            OnFault = fault => Finish("fail,host," + Line(fault.ToString())),
        });
        // The driver keeps the handler, and so does the app, so that its peer lives as long as the run.
        _handler = new PeeredBenchHandler();
        BenchDriver.SetHandler(_handler);
        return true;
    }

    // Apps built with the iOS 27 SDK must adopt the scene life cycle, or they do not launch.
    public override UISceneConfiguration GetConfiguration(
        UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        new("Default", connectingSceneSession.Role) { DelegateType = typeof(SceneDelegate) };

    /// <summary>Prints a run's result, each line with the prefix the runner looks for, and ends the app.</summary>
    internal static void Finish(string driverLines)
    {
        var device = $"{HardwareModel()} iOS {UIDevice.CurrentDevice.SystemVersion}";
        foreach (var line in BenchRun.Result("ios", device, driverLines).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Console.WriteLine(BenchRun.LinePrefix + line);
        Console.WriteLine(BenchRun.Done);
        Console.Out.Flush();
        Environment.Exit(driverLines.Contains("fail,", StringComparison.Ordinal) ? 1 : 0);
    }

    private static string Line(string text) => text.ReplaceLineEndings(" | ").Replace(',', ';');

    // The device's model, as iPhone12,8: UIDevice gives only "iPhone".
    private static unsafe string HardwareModel()
    {
        var buffer = stackalloc byte[64];
        nuint length = 64;
        return sysctlbyname("hw.machine", buffer, &length, null, 0) == 0
            ? Marshal.PtrToStringUTF8((IntPtr)buffer) ?? "unknown"
            : "unknown";
    }

    [DllImport("libc")]
    private static extern unsafe int sysctlbyname(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte* value, nuint* length, void* newValue, nuint newLength);
}

/// <summary>The delegate of the app's one scene, whose window shows the benchmark's screen.</summary>
[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    // Kept for the app's life: a container nothing holds is collected, and its screen's port with it, and the
    // screen's calls then do nothing.
    private OahuContainer? _container;

    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        try
        {
            _container = OahuScreens.CreateContainer<ISeamBenchViewModel>(new BenchViewModel());
            Window = new UIWindow((UIWindowScene)scene) { RootViewController = _container.ViewController };
            Window.MakeKeyAndVisible();
        }
        catch (Exception failure)
        {
            AppDelegate.Finish("fail,host," + failure.ToString().ReplaceLineEndings(" | ").Replace(',', ';'));
        }
    }
}

/// <summary>
/// The peered side in C#: what an app's code does to show the same values through a binding. It sets the native
/// model's members through its peer, and for the list makes a native row through a peer of its own for each row.
/// Each row's peer is disposed once the model has the rows, which is the least a peered app can leave to the
/// collector. One case of the memory count disposes none, as code that leaves its peers to the collector does.
/// </summary>
internal sealed class PeeredBenchHandler : PeeredHandler
{
    private readonly BenchMemory _memory = new();
    private PeeredModel? _model;
    private BenchCursor _cursor;

    public override void Attach(PeeredModel model)
    {
        _model = model;
        // The Oahu model starts with the first status, so the peered model does too.
        var status = BenchData.Statuses[0];
        model.SetStatus(status.Title, status.Count, status.Busy, status.Progress);
    }

    public override void Noop()
    {
    }

    public override void Increment() => _model!.Count = _cursor.NextCount();

    public override void NextStatusByProperties()
    {
        var status = BenchData.Statuses[_cursor.NextStatus()];
        var model = _model!;
        model.Title = status.Title;
        model.StatusCount = status.Count;
        model.Busy = status.Busy;
        model.Progress = status.Progress;
    }

    public override void NextStatusByCall()
    {
        var status = BenchData.Statuses[_cursor.NextStatus()];
        _model!.SetStatus(status.Title, status.Count, status.Busy, status.Progress);
    }

    public override void NextRows() => SetRows(dispose: true);

    public override void NextRowsKept() => SetRows(dispose: false);

    private void SetRows(bool dispose)
    {
        var rows = BenchData.RowSets[_cursor.NextRows()];
        var peers = new PeeredRow[rows.Length];
        for (var index = 0; index < rows.Length; index++)
            peers[index] = new PeeredRow(rows[index].Key, rows[index].Text, rows[index].Done);
        _model!.Rows = peers;
        if (!dispose)
            return;
        foreach (var peer in peers)
            peer.Dispose();
    }

    public override void NextDocument() => _model!.Document = BenchData.Documents[_cursor.NextDocument()];

    public override void NextBlob()
    {
        // An array crosses as an NSData made from it for the call, as a string crosses as an NSString the binding
        // makes, and its peer is disposed once the model has the bytes.
        using var data = NSData.FromArray(BenchData.BlobArrays[_cursor.NextBlob()]);
        _model!.Blob = data;
    }

    public override string ExpectedStatus(nint index) => BenchRun.ExpectedStatus((int)index);

    public override void Settle() => BenchRun.Settle();

    public override nint Collections() => BenchRun.Collections();

    public override void MemoryStart() => _memory.Start();

    public override string MemoryEnd() => _memory.End();

    public override void Finished(string lines) => AppDelegate.Finish(lines);
}
