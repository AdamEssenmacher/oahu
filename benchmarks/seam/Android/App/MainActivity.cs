using System.Globalization;
using System.Runtime.InteropServices;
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
    private string _mainThreadCpu = "not pinned";
    private PeeredBenchHandler? _handler;
    private int _finished;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        _mainThreadCpu = PinToFastestCpu();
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

    /// <summary>
    /// Writes a run's result to the app's external files folder and logs the run's last line. Only the first call
    /// writes: a failure the host reports does not end the app, so the driver goes on and would otherwise put its own
    /// result, which may hold no failure, in the place of the host's.
    /// </summary>
    internal void Finish(string driverLines)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0)
            return;
        var device = $"{Build.Model} Android {Build.VERSION.Release}";
        var file = Path.Combine(GetExternalFilesDir(null)!.AbsolutePath, ResultFile);
        // Written under another name first, so that the file the runner waits for is whole when it appears.
        var lines = "info,mainThreadCpu," + _mainThreadCpu + "\n" + driverLines;
        File.WriteAllText(file + ".tmp", BenchRun.Result("android", device, lines) + BenchRun.Done + "\n");
        File.Move(file + ".tmp", file, overwrite: true);
        Log.Info(Tag, BenchRun.Done);
    }

    private static string Line(string text) => text.ReplaceLineEndings(" | ").Replace(',', ';');

    /// <summary>
    /// Keeps the calling thread, the UI thread, on the processor with the highest top frequency, and says which. A
    /// phone's processors are of several speeds, and a thread that moves between them takes a different time for the
    /// same work, which reads as noise between one block of samples and the next.
    /// </summary>
    private static string PinToFastestCpu()
    {
        var fastest = -1;
        var highest = 0L;
        for (var cpu = 0; cpu < System.Environment.ProcessorCount && cpu < 64; cpu++)
        {
            try
            {
                var text = File.ReadAllText($"/sys/devices/system/cpu/cpu{cpu}/cpufreq/cpuinfo_max_freq");
                var frequency = long.Parse(text.Trim(), CultureInfo.InvariantCulture);
                if (frequency >= highest)
                    (fastest, highest) = (cpu, frequency);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or FormatException)
            {
                return "not pinned: " + Line(failure.Message);
            }
        }

        if (fastest < 0)
            return "not pinned: no processor found";
        var mask = 1UL << fastest;
        // Zero is the calling thread.
        return sched_setaffinity(0, sizeof(ulong), ref mask) == 0
            ? $"{fastest} of {highest} kHz"
            : $"not pinned: error {Marshal.GetLastPInvokeError()}";
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int sched_setaffinity(int pid, nint size, ref ulong mask);
}

/// <summary>
/// The peered side in C#: what an app's code does to show the same values through a binding. It sets the native
/// model's members through its peer, and for the list makes a native row through a peer of its own for each row.
/// Each row's peer is disposed once the model has the rows, which is the least a peered app can leave to the
/// collectors. One case of the memory count disposes none, as code that leaves its peers to the collectors does.
/// </summary>
internal sealed class PeeredBenchHandler(MainActivity activity) : Java.Lang.Object, IPeeredHandler
{
    private IPeeredModel? _model;
    private BenchCursor _cursor;
    private BenchSplit? _split;
    private readonly BenchMemory _memory = new();
    private int _referencesBefore, _referencesPeak;

    // Made at the split's first call, after the cases, so that it is no part of what they measure.
    private BenchSplit Split => _split ??= new BenchSplit();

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

    public void NextRows() => SetRows(dispose: true);

    public void NextRowsKept() => SetRows(dispose: false);

    private void SetRows(bool dispose)
    {
        var rows = BenchData.RowSets[_cursor.NextRows()];
        var peers = new PeeredRow[rows.Length];
        for (var index = 0; index < rows.Length; index++)
            peers[index] = new PeeredRow(rows[index].Key, rows[index].Text, rows[index].Done);
        _model!.SetRows(peers);
        if (!dispose)
            return;
        foreach (var peer in peers)
            peer.Dispose();
    }

    public void NextDocument() => _model!.SetDocument(BenchData.Documents[_cursor.NextDocument()]);

    public void NextBlob() => _model!.SetBlob(BenchData.BlobArrays[_cursor.NextBlob()]);

    public string ExpectedStatus(int index) => BenchRun.ExpectedStatus(index);

    public byte[]? SplitReplay(int stream) => Split.Replay(stream);

    public byte[]? SplitMessage(int member) => Split.Message(member);

    public long SplitTime(int member, int count) => Split.Time(member, count);

    public void Settle() => BenchRun.Settle();

    public int Collections() => BenchRun.Collections();

    public void MemoryStart()
    {
        _referencesBefore = _referencesPeak = GlobalReferences();
        _memory.Start();
    }

    public void MemorySample() => _referencesPeak = Math.Max(_referencesPeak, GlobalReferences());

    public string MemoryEnd()
    {
        var managed = _memory.End();
        var after = GlobalReferences();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{managed};grefsBefore={_referencesBefore};grefsPeak={Math.Max(_referencesPeak, after)};grefsAfter={after};" +
            $"weakGrefsAfter={Java.Interop.JniRuntime.CurrentRuntime.WeakGlobalReferenceCount}");
    }

    public int GlobalReferences() => Java.Interop.JniRuntime.CurrentRuntime.GlobalReferenceCount;

    public void Finished(string? lines) => activity.Finish(lines ?? "fail,driver,no lines");
}
