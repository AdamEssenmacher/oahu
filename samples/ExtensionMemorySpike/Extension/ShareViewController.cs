using System.Runtime.InteropServices;
using AdamE.Oahu;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace ExtensionMemorySpike;

// Throwaway measurement spike for #878: one Oahu screen in a share extension that reports its own memory.
[Register("ShareViewController")]
public sealed class ShareViewController : UIViewController
{
    private OahuContainer? _container;

    public ShareViewController(NativeHandle handle) : base(handle) { }

    [Export("initWithNibName:bundle:")]
    public ShareViewController(string? nibName, NSBundle? bundle) : base(nibName, bundle) { }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.SystemBackground;
        _container = OahuScreens.CreateContainer<IMemoryViewModel>(new MemoryReport(Complete));
        var child = _container.ViewController;
        AddChildViewController(child);
        child.View!.Frame = View.Bounds;
        child.View.AutoresizingMask = UIViewAutoresizing.FlexibleDimensions;
        View.AddSubview(child.View);
        child.DidMoveToParentViewController(this);
    }

    private void Complete()
    {
        var container = _container;
        _container = null;
        ExtensionContext?.CompleteRequest([], _ => { });
        container?.Dispose();
    }
}

public sealed class MemoryReport : IMemoryViewModel, IDisposable
{
    private const string Prefix = "OAHU-SPIKE-878";
    private readonly StateSource<string> _footprint = new("");
    private readonly StateSource<string> _peak = new("");
    private readonly StateSource<string> _available = new("");
    private readonly Action _done;
    private readonly NSTimer _timer;

    public MemoryReport(Action done)
    {
        _done = done;
        Refresh();
        _timer = NSTimer.CreateRepeatingScheduledTimer(1.0, _ => Refresh());
    }

    public IOahuState<string> Footprint => _footprint;

    public IOahuState<string> Peak => _peak;

    public IOahuState<string> Available => _available;

    public void Done() => _done();

    public void Dispose() => _timer.Invalidate();

    private void Refresh()
    {
        var (footprint, peak) = Memory.Footprint();
        var available = (long)Memory.Available();
        _footprint.Set(Mb(footprint));
        _peak.Set(Mb(peak));
        _available.Set(Mb(available));
        Memory.Log($"{Prefix} footprint={Mb(footprint)} peak={Mb(peak)} available={Mb(available)}");
    }

    private static string Mb(long bytes) => bytes < 0 ? "unavailable" : $"{bytes / 1048576.0:F1} MB";
}

internal static partial class Memory
{
    private const string System = "/usr/lib/libSystem.B.dylib";
    private const int TaskVmInfo = 22;
    private const int PhysFootprintOffset = 144;
    private const int PeakOffset = 168;
    private const int BufferBytes = 512;

    public static unsafe (long Footprint, long Peak) Footprint()
    {
        var buffer = stackalloc byte[BufferBytes];
        var count = BufferBytes / 4;
        if (task_info(mach_task_self(), TaskVmInfo, buffer, ref count) != 0)
            return (-1, -1);
        var footprint = count * 4 >= PhysFootprintOffset + 8 ? *(long*)(buffer + PhysFootprintOffset) : -1;
        var peak = count * 4 >= PeakOffset + 8 ? *(long*)(buffer + PeakOffset) : -1;
        return (footprint, peak);
    }

    public static nuint Available() => os_proc_available_memory();

    // NSLog with the message as its format: the message holds no '%'.
    public static void Log(string message)
    {
        using var text = new NSString(message.Replace("%", "%%"));
        NSLog(text.Handle);
    }

    [LibraryImport(System)]
    private static partial uint mach_task_self();

    [LibraryImport(System)]
    private static unsafe partial int task_info(uint task, int flavor, byte* info, ref int count);

    [LibraryImport(System)]
    private static partial nuint os_proc_available_memory();

    [LibraryImport("/System/Library/Frameworks/Foundation.framework/Foundation")]
    private static partial void NSLog(IntPtr format);
}
