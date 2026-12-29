using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// The two tables match OahuGtk/model.vala. Each window owns its model and exporter,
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
        internal delegate* unmanaged<nint, int, void> Run;
        internal delegate* unmanaged<nint, void> Close;
    }

    private const string Library = "oahu-gtk";

    [LibraryImport(Library, EntryPoint = "oahu_gtk_lookup", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Lookup(string contract, out Provider provider);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_model_attach")]
    private static partial void Attach(nint model, in Port port);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_model_deliver")]
    private static partial int Deliver(nint model, int stream, byte* message, int length);

    [LibraryImport(Library, EntryPoint = "oahu_gtk_release")]
    private static partial void Release(nint model);

    private readonly GlibDispatcher _dispatcher;
    private readonly OahuExporter _exporter;
    private readonly Provider _provider;
    private OahuScreen<GtkScreen>? _owner;
    private GCHandle _handle;
    private nint _model;

    internal GtkScreen(GlibDispatcher dispatcher, OahuExporter exporter)
    {
        _dispatcher = dispatcher;
        _exporter = exporter;
        if (Lookup(exporter.ContractName, out _provider) == 0)
            throw new InvalidOperationException($"No GTK screen provider for {exporter.ContractName}.");
        if (_provider.Version != 1 || _provider.Create == null || _provider.Show == null)
            throw new InvalidOperationException($"Incompatible GTK screen provider for {exporter.ContractName}.");
    }

    public ulong ContractHash => _provider.Hash;

    internal IDisposable Open()
    {
        // The core compares ContractHash before calling CreateScreen.
        _owner = _exporter.CreateOwnedScreen(this, static screen => screen.Destroy());
        _dispatcher.Screens.Add(this);
        return this;
    }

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
                Run = &Run,
                Close = &Close
            };
            Attach(_model, in port);
            if (_provider.Show(_model) == 0)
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
            if (Deliver(_model, stream, data, message.Length) == 0)
                _exporter.ReportFault("Invalid GTK state message.");
    }

    public void Complete(long call) => _exporter.ReportFault("Unexpected GTK call completion.");

    private static GtkScreen Screen(nint context) => (GtkScreen)GCHandle.FromIntPtr(context).Target!;

    [UnmanagedCallersOnly]
    private static void Subscribe(nint context, int stream) => Screen(context)._exporter.Subscribe(stream);

    [UnmanagedCallersOnly]
    private static void Run(nint context, int member) => Screen(context)._exporter.Run(member, []);

    [UnmanagedCallersOnly]
    private static void Close(nint context)
    {
        // Let GTK finish removing the window before releasing the model and its callbacks.
        var screen = Screen(context);
        screen._dispatcher.TryPost(() =>
        {
            screen.Dispose();
            if (screen._dispatcher.Screens.Count == 0)
                OahuScreens.Exit();
        });
    }
}
