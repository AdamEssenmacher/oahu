using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// One native model and one sink per exporter. The handle remains valid through native destruction.
// Both tables match the C declarations in oahu-qt.h. No argument buffer outlives its call.
internal sealed unsafe partial class QtScreen : IOahuScreenProvider<QtScreen>, IOahuSink, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Provider
    {
        internal uint Version;
        internal ulong Hash;
        internal delegate* unmanaged<nint> Create;
        internal delegate* unmanaged<nint, Port*, int, int> Open;
        internal delegate* unmanaged<nint, int, byte*, int, void> Receive;
        internal delegate* unmanaged<nint, long, void> Complete;
        internal delegate* unmanaged<nint, void> Destroy;
        internal delegate* unmanaged<nint, long> Register;
        internal delegate* unmanaged<long, void> Unregister;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Port
    {
        internal nint Context;
        internal delegate* unmanaged<nint, int, void> Subscribe;
        internal delegate* unmanaged<nint, int, void> Unsubscribe;
        internal delegate* unmanaged<nint, int, byte*, int, void> Run;
        internal delegate* unmanaged<nint, int, long, byte*, int, int> RunAwaited;
        internal delegate* unmanaged<nint, long, void> Cancel;
        internal delegate* unmanaged<nint, byte*, void> Fault;
        internal delegate* unmanaged<nint, void> Close;
    }

    private readonly OahuExporter _exporter;
    private readonly HashSet<QtScreen> _screens;
    private readonly Provider* _provider;
    private readonly bool _mounted;
    private GCHandle _handle;
    private nint _model;
    private OahuScreen<QtScreen>? _owner;
    private bool _closeRequested;

    [LibraryImport(QtDispatcher.Library, EntryPoint = "oahu_qt_provider", StringMarshalling = StringMarshalling.Utf8)]
    private static partial Provider* Find(string name);

    internal QtScreen(OahuExporter exporter, HashSet<QtScreen> screens, bool mounted)
    {
        _exporter = exporter;
        _screens = screens;
        _mounted = mounted;
        _provider = Find(exporter.ContractName);
        if (_provider == null)
            throw new InvalidOperationException($"No Qt screen provider for {exporter.ContractName}.");
        if (_provider->Version != 2)
            throw new InvalidOperationException($"Incompatible Qt bridge for {exporter.ContractName}. Rebuild the native screens.");
    }

    public ulong ContractHash => _provider->Hash;

    internal void Open(IDisposable? owned)
    {
        _owner = _exporter.CreateOwnedScreen(this, static screen => screen.Destroy(), owned);
        _screens.Add(this);
        if (_closeRequested)
            Dispose();
    }

    internal OahuMount Register() =>
        _owner!.RegisterMount(static screen => screen._provider->Register(screen._model), id => _provider->Unregister(id));

    QtScreen IOahuScreenProvider<QtScreen>.CreateScreen(OahuExporter exporter)
    {
        _handle = GCHandle.Alloc(this);
        try
        {
            _model = _provider->Create();
            if (_model == 0)
                throw new InvalidOperationException($"Could not create the Qt model for {exporter.ContractName}.");
            exporter.Connect(this);
            var port = new Port
            {
                Context = GCHandle.ToIntPtr(_handle),
                Subscribe = &Subscribe,
                Unsubscribe = &Unsubscribe,
                Run = &Run,
                RunAwaited = &RunAwaited,
                Cancel = &Cancel,
                Fault = &Fault,
                Close = &Close
            };
            if (_provider->Open(_model, &port, _mounted ? 1 : 0) == 0)
                throw new InvalidOperationException($"Could not open the Qt {(_mounted ? "mount" : "window")} for {exporter.ContractName}.");
            return this;
        }
        catch
        {
            // Creation can have queued a change before the window failed. Detach the sink
            // before CreateScreen unwinds and the core drains that change.
            try { exporter.Dispose(); }
            finally { Destroy(); }
            throw;
        }
    }

    public void Dispose()
    {
        _closeRequested = true;
        _owner?.Dispose();
    }

    private void Destroy()
    {
        _screens.Remove(this);
        if (_model != 0)
        {
            _provider->Destroy(_model);
            _model = 0;
        }
        _handle.Free();
    }

    public void Receive(int stream, ReadOnlySpan<byte> message)
    {
        fixed (byte* bytes = message)
            _provider->Receive(_model, stream, bytes, message.Length);
    }

    public void Complete(long call) => _provider->Complete(_model, call);

    private static QtScreen Screen(nint context) => (QtScreen)GCHandle.FromIntPtr(context).Target!;

    [UnmanagedCallersOnly]
    private static void Subscribe(nint context, int stream) => Screen(context)._exporter.Subscribe(stream);

    [UnmanagedCallersOnly]
    private static void Unsubscribe(nint context, int stream) => Screen(context)._exporter.Unsubscribe(stream);

    [UnmanagedCallersOnly]
    private static void Run(nint context, int member, byte* bytes, int length)
    {
        var exporter = Screen(context)._exporter;
        if (length < 0 || (length != 0 && bytes == null))
            exporter.ReportFault("Invalid Qt argument buffer.");
        else
            exporter.Run(member, new ReadOnlySpan<byte>(bytes, length));
    }

    [UnmanagedCallersOnly]
    private static int RunAwaited(nint context, int member, long call, byte* bytes, int length)
    {
        var exporter = Screen(context)._exporter;
        if (length < 0 || (length != 0 && bytes == null))
        {
            exporter.ReportFault("Invalid Qt argument buffer.");
            return 1;
        }
        return exporter.RunAwaited(member, call, new ReadOnlySpan<byte>(bytes, length)) ? 1 : 0;
    }

    [UnmanagedCallersOnly]
    private static void Cancel(nint context, long call) => Screen(context)._exporter.Cancel(call);

    [UnmanagedCallersOnly]
    private static void Fault(nint context, byte* message) =>
        Screen(context)._exporter.ReportFault(Marshal.PtrToStringUTF8((nint)message) ?? "Qt screen fault.");

    [UnmanagedCallersOnly]
    private static void Close(nint context)
    {
        var screen = Screen(context);
        try { screen.Dispose(); }
        catch (Exception error) { screen._exporter.ReportFault("Qt screen close failed.", error); }
    }
}
