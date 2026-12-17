using AdamE.Oahu;
using Android.Content.PM;
using Android.OS;
using Android.Util;
using Android.Views;
using AndroidX.Activity;
using Com.Example.Seambench.Peered;

namespace SeamBench;

/// <summary>
/// Shows the benchmark's screen, whose Kotlin driver times each case over the Oahu model and over the peered handler,
/// and writes the driver's result to the app's external files folder when it is done. run-android.sh waits for the
/// file and pulls it.
/// </summary>
// The configuration changes are the activity's own, so that none recreates it while the run is at work.
[Activity(Label = "Seam Bench", Name = "com.adamessenmacher.oahu.seambench.MainActivity", MainLauncher = true, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize |
        ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.FontScale | ConfigChanges.UiMode |
        ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public sealed class MainActivity : ComponentActivity
{
    internal const string Tag = "SeamBench";
    internal const string ResultFile = "result.csv";

    private OahuContainer? _screen;
    private PeeredBenchHandler? _handler;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        try
        {
            OahuScreens.Initialize(new OahuHostOptions
            {
                OnFailure = failure => Finish("fail,host," + Line(failure.ContractName + "." + failure.MemberName + ": " + failure.Exception)),
                OnFault = fault => Finish("fail,host," + Line(fault.ToString())),
            });
            // The driver keeps the handler, and so does the activity, as it keeps the screen.
            _handler = new PeeredBenchHandler(this);
            Com.Example.Seambench.Peered.Peered.Handler = _handler;
            _screen = OahuScreens.CreateContainer<ISeamBenchViewModel>(this, new BenchViewModel());
            SetContentView(_screen.View);
        }
        catch (Exception failure)
        {
            Finish("fail,host," + Line(failure.ToString()));
        }
    }

    protected override void OnDestroy()
    {
        _screen?.Dispose();
        _screen = null;
        base.OnDestroy();
    }

    /// <summary>Writes a run's result to the app's external files folder and logs the run's last line.</summary>
    internal void Finish(string driverLines)
    {
        var device = $"{Build.Model} Android {Build.VERSION.Release}";
        var file = Path.Combine(GetExternalFilesDir(null)!.AbsolutePath, ResultFile);
        // Written under another name first, so that the file the runner waits for is whole when it appears.
        File.WriteAllText(file + ".tmp", BenchRun.Result("android", device, driverLines) + BenchRun.Done + "\n");
        File.Move(file + ".tmp", file, overwrite: true);
        Log.Info(Tag, BenchRun.Done);
    }

    private static string Line(string text) => text.ReplaceLineEndings(" | ").Replace(',', ';');
}

/// <summary>
/// The peered side in C#: what an app's code does to show the same values through a binding. It sets the native
/// model's members through its peer, and for the list makes a native row through a peer of its own for each row.
/// Each row's peer is disposed once the model has the rows, which is the least a peered app can leave to the
/// collectors.
/// </summary>
internal sealed class PeeredBenchHandler(MainActivity activity) : Java.Lang.Object, IPeeredHandler
{
    private IPeeredModel? _model;
    private BenchCursor _cursor;

    public void Attach(IPeeredModel? model)
    {
        _model = model!;
        // The Oahu model starts with the first status, so the peered model does too.
        var status = BenchData.Statuses[0];
        _model.SetStatus(status.Title, status.Count, status.Busy, status.Progress);
    }

    public void Noop()
    {
    }

    public void Increment() => _model!.SetCount(_cursor.NextCount());

    public void NextStatusByProperties()
    {
        var status = BenchData.Statuses[_cursor.NextStatus()];
        var model = _model!;
        model.SetTitle(status.Title);
        model.SetStatusCount(status.Count);
        model.SetBusy(status.Busy);
        model.SetProgress(status.Progress);
    }

    public void NextStatusByCall()
    {
        var status = BenchData.Statuses[_cursor.NextStatus()];
        _model!.SetStatus(status.Title, status.Count, status.Busy, status.Progress);
    }

    public void NextRows()
    {
        var rows = BenchData.RowSets[_cursor.NextRows()];
        var peers = new PeeredRow[rows.Length];
        for (var index = 0; index < rows.Length; index++)
            peers[index] = new PeeredRow(rows[index].Key, rows[index].Text, rows[index].Done);
        _model!.SetRows(peers);
        foreach (var peer in peers)
            peer.Dispose();
    }

    public void NextDocument() => _model!.SetDocument(BenchData.Documents[_cursor.NextDocument()]);

    public void Settle() => BenchRun.Settle();

    public int Collections() => BenchRun.Collections();

    public void Finished(string? lines) => activity.Finish(lines ?? "fail,driver,no lines");
}
