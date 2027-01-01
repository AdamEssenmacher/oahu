using System.Runtime.InteropServices;

namespace AdamE.Oahu;

internal static unsafe partial class GLib
{
    private const string Library = "libglib-2.0.so.0";

    [LibraryImport("libc", EntryPoint = "gettid")]
    internal static partial int GetThreadId();

    [LibraryImport(Library, EntryPoint = "g_main_context_default")]
    internal static partial nint DefaultContext();

    [LibraryImport(Library, EntryPoint = "g_main_context_acquire")]
    internal static partial int Acquire(nint context);

    [LibraryImport(Library, EntryPoint = "g_main_context_release")]
    internal static partial void Release(nint context);

    [LibraryImport(Library, EntryPoint = "g_main_context_iteration")]
    internal static partial int Iterate(nint context, int mayBlock);

    [LibraryImport(Library, EntryPoint = "g_idle_add_full")]
    internal static partial uint AddIdle(int priority, delegate* unmanaged<nint, int> callback,
        nint data, nint destroy);

    [LibraryImport(Library, EntryPoint = "g_source_remove")]
    internal static partial int RemoveSource(uint id);
}
