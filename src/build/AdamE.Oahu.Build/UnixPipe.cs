using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AdamE.Oahu.Build;

/// <summary>
/// Opens a Unix FIFO for reading without waiting for something to write to it.
/// </summary>
/// <remarks>
/// A FIFO's open for reading returns only once something has opened it for writing, and so never when nothing does.
/// .NET has no open that does not wait, and it tells a pipe from a file only by a handle that is already open. So the
/// system's own <c>open</c> is called with <c>O_NONBLOCK</c>, which returns at once for a FIFO and opens a regular
/// file as it would without the flag.
/// </remarks>
internal static partial class UnixPipe
{
    // The flags of open(2), which each system numbers in its own way. O_RDONLY is 0 on both. Linux's are the same on
    // every architecture .NET runs on.
    private const int LinuxNonBlocking = 0x800;
    private const int LinuxCloseOnExec = 0x80000;
    private const int MacNonBlocking = 0x4;
    private const int MacCloseOnExec = 0x1000000;

    // EINTR, on both systems.
    private const int Interrupted = 4;

    /// <summary>
    /// The pipe at the path, open for reading whether or not anything writes to it, or null when the path is not a
    /// pipe's. It is null too when the path cannot be opened, when the system is neither Linux nor macOS, and when
    /// the system's library cannot be called: what the path names is then for .NET's own open to find and to report.
    /// </summary>
    internal static FileStream? Open(string path)
    {
        int flags;
        if (OperatingSystem.IsLinux())
            flags = LinuxNonBlocking | LinuxCloseOnExec;
        else if (OperatingSystem.IsMacOS())
            flags = MacNonBlocking | MacCloseOnExec;
        else
            return null;

        int descriptor;
        try
        {
            do
                descriptor = open(path, flags);
            while (descriptor < 0 && Marshal.GetLastPInvokeError() == Interrupted);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        if (descriptor < 0)
            return null;

        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            if (handle.Type == FileHandleType.Pipe)
                return new FileStream(handle, FileAccess.Read, bufferSize: 0, handle.IsAsync);
        }
        catch
        {
            handle.Dispose();
            throw;
        }

        handle.Dispose();
        return null;
    }

    // open(2) with no third argument, which it reads only when it creates a file.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);
}
