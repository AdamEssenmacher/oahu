using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// The two tables match OahuGtk/model.vala. Each screen owns its model and exporter,
// even when two windows display the same C# object.
internal sealed unsafe partial class GtkScreen : IOahuScreenProvider<GtkScreen>, IOahuSink, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Provider
    {
        internal uint Version;
        internal ulong Hash;
        internal delegate* unmanaged<nint> Create;
        internal delegate* unmanaged<nint, int> Show;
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

    private const string Library = "oahu-gtk";

    [LibraryImport(Library, EntryPoint = "oahu_gtk_lookup", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Lookup(string contract, out Provider provider);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_model_attach")]
    private static partial int Attach(nint model, in Port port);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_model_deliver")]
    private static partial void Deliver(nint model, int stream, byte* message, int length);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_model_complete")]
    private static partial void CompleteCall(nint model, long call);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_release")]
    private static partial void Release(nint model);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_register_mount")]
    private static partial long RegisterModel(nint model);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_unregister_mount")]
    private static partial void UnregisterModel(long id);

    private readonly bool _mounted;
    private readonly GlibDispatcher _dispatcher;
    private readonly OahuExporter _exporter;
    private readonly Provider _provider;
    private OahuScreen<GtkScreen>? _owner;
    private GCHandle _handle;
    private nint _model;

    internal GtkScreen(GlibDispatcher dispatcher, OahuExporter exporter, bool mounted)
    {
        _dispatcher = dispatcher;
        _mounted = mounted;
        _exporter = exporter;
        if (Lookup(exporter.ContractName, out _provider) == 0)
            throw new InvalidOperationException($"No GTK screen provider for {exporter.ContractName}.");
        if (_provider.Version != 2 || _provider.Create == null)
            throw new InvalidOperationException($"Incompatible GTK screen provider for {exporter.ContractName}.");
    }

    public ulong ContractHash => _provider.Hash;

    internal void Open(IDisposable? owned)
    {
        // The core compares ContractHash before calling CreateScreen.
        _owner = _exporter.CreateOwnedScreen(this, static screen => screen.Destroy(), owned);
        _dispatcher.Screens.Add(this);
    }

    internal OahuMount Register() =>
        _owner!.RegisterMount(static screen => RegisterModel(screen._model), UnregisterModel);

    GtkScreen IOahuScreenProvider<GtkScreen>.CreateScreen(OahuExporter exporter)
    {
        _handle = GCHandle.Alloc(this);
        try
        {
            _model = _provider.Create();
            if (_model == 0)
                throw new InvalidOperationException($"Could not create the GTK model for {exporter.ContractName}.");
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
            if (Attach(_model, in port) == 0)
                throw new InvalidOperationException($"Could not attach the GTK model for {exporter.ContractName}.");
            if (!_mounted && (_provider.Show == null || _provider.Show(_model) == 0))
                throw new InvalidOperationException($"Could not open the GTK window for {exporter.ContractName}.");
            return this;
        }
        catch
        {
            // A failed presentation can already have subscribed and queued deliveries.
            try { exporter.Dispose(); }
            finally { Destroy(); }
            throw;
        }
    }

    public void Dispose() => _owner?.Dispose();

    private void Destroy()
    {
        _dispatcher.Screens.Remove(this);
        if (_model != 0)
        {
            Release(_model);
            _model = 0;
        }
        _handle.Free();
    }

    public void Receive(int stream, ReadOnlySpan<byte> message)
    {
        fixed (byte* data = message)
            Deliver(_model, stream, data, message.Length);
    }

    public void Complete(long call) => CompleteCall(_model, call);

    private static GtkScreen Screen(nint context) => (GtkScreen)GCHandle.FromIntPtr(context).Target!;

    [UnmanagedCallersOnly]
    private static void Subscribe(nint context, int stream) => Screen(context)._exporter.Subscribe(stream);

    [UnmanagedCallersOnly]
    private static void Unsubscribe(nint context, int stream) => Screen(context)._exporter.Unsubscribe(stream);

    [UnmanagedCallersOnly]
    private static void Run(nint context, int member, byte* data, int size) =>
        Screen(context)._exporter.Run(member, new ReadOnlySpan<byte>(data, size));

    [UnmanagedCallersOnly]
    private static int RunAwaited(nint context, int member, long call, byte* data, int size) =>
        Screen(context)._exporter.RunAwaited(member, call, new ReadOnlySpan<byte>(data, size)) ? 1 : 0;

    [UnmanagedCallersOnly]
    private static void Cancel(nint context, long call) => Screen(context)._exporter.Cancel(call);

    [UnmanagedCallersOnly]
    private static void Fault(nint context, byte* reason) =>
        Screen(context)._exporter.ReportFault(Marshal.PtrToStringUTF8((nint)reason) ?? "Invalid GTK message.");

    [UnmanagedCallersOnly]
    private static void Close(nint context)
    {
        // Let GTK finish removing the window before releasing the model and its callbacks.
        var screen = Screen(context);
        screen._dispatcher.TryPost(() =>
        {
            screen.Dispose();
            if (!screen._mounted && !screen._dispatcher.Screens.Any(other => !other._mounted))
                OahuScreens.Exit();
        });
    }
}
