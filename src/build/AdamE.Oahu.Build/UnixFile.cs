using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AdamE.Oahu.Build;

/// <summary>
/// Opens a file for reading on Linux and macOS without waiting, where .NET's own open of a FIFO waits for something
/// to write to it.
/// </summary>
/// <remarks>
/// <para>
/// A FIFO's open for reading returns only once something has opened it for writing, and so never when nothing does.
/// .NET has no open that does not wait, and it tells a pipe from a file only by a handle that is already open. So the
/// system's own <c>open</c> is called with <c>O_NONBLOCK</c>, which returns at once for a FIFO and opens a regular
/// file as it would without the flag. The path is opened once, and everything is read through that one handle, so
/// nothing put at the path afterwards is opened.
/// </para>
/// <para>
/// The flag is taken off again as soon as the open has returned. .NET reads a handle that has it as a stream with no
/// positions: a read after a seek goes on from where the last read ended, with no error, so an assembly whose
/// metadata is read by a seek would be misread.
/// </para>
/// <para>
/// What .NET's open does besides is done here: a folder is refused, and the file is locked as shared, as .NET locks
/// one opened with <see cref="FileShare.Read"/>, so that a file another process holds with nothing shared is
/// refused. No lock is taken when .NET's <c>System.IO.DisableFileLocking</c> setting is on. What is refused is said
/// in the system's words, not in .NET's.
/// </para>
/// </remarks>
internal static partial class UnixFile
{
    // The flags of open(2), which each system numbers in its own way. O_RDONLY is 0 on both. Linux's are the same on
    // every architecture .NET runs on.
    private const int LinuxNonBlocking = 0x800;
    private const int LinuxCloseOnExec = 0x80000;
    private const int MacNonBlocking = 0x4;
    private const int MacCloseOnExec = 0x1000000;

    // The operations of flock(2), which both systems number alike: LOCK_SH and LOCK_NB.
    private const int LockShared = 1;
    private const int LockWithoutWaiting = 4;

    // F_SETFL, the command of fcntl(2) that sets a descriptor's status flags, on both systems.
    private const int SetStatusFlags = 4;

    // EINTR, on both systems, and EWOULDBLOCK, on each.
    private const int Interrupted = 4;
    private const int LinuxWouldBlock = 11;
    private const int MacWouldBlock = 35;

    /// <summary>
    /// The file at the path, open for reading, whatever it is: a pipe is open whether or not anything writes to it.
    /// Null when the system is neither Linux nor macOS, or its library cannot be called: the file is then for .NET
    /// to open.
    /// </summary>
    /// <exception cref="IOException">
    /// The system does not open the path, the path is a folder's, or another process holds the file with no reading
    /// shared. The message says which, and does not name the path.
    /// </exception>
    internal static FileStream? Open(string path)
    {
        int flags, wouldBlock;
        if (OperatingSystem.IsLinux())
            (flags, wouldBlock) = (LinuxNonBlocking | LinuxCloseOnExec, LinuxWouldBlock);
        else if (OperatingSystem.IsMacOS())
            (flags, wouldBlock) = (MacNonBlocking | MacCloseOnExec, MacWouldBlock);
        else
            return null;

        int descriptor, error;
        try
        {
            do
            {
                descriptor = open(path, flags);
                error = Marshal.GetLastPInvokeError();
            }
            while (descriptor < 0 && error == Interrupted);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        if (descriptor < 0)
            throw new IOException($"{Marshal.GetPInvokeErrorMessage(error)}.");

        // The open has returned, so nothing is left for O_NONBLOCK to do, and .NET loses every seek on a handle that
        // has it. No status flag is left set: the open set no other.
        var cleared = OnStack ? fcntl(descriptor, SetStatusFlags, 0, 0, 0, 0, 0, 0, 0) : fcntl(descriptor, SetStatusFlags, 0);
        error = Marshal.GetLastPInvokeError();

        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            if (cleared < 0)
                throw new IOException($"{Marshal.GetPInvokeErrorMessage(error)}.");

            // A handle .NET still takes for one that does not wait is one it would misread, so it is not read.
            if (handle.IsAsync)
                throw new IOException("its handle could not be set to wait for what it reads.");
            if (handle.Type == FileHandleType.Directory)
                throw new IOException("it is a folder.");

            // As .NET's open, only a lock another holds refuses the file: a file system that has no locks does not.
            if (!LockingDisabled(
                    Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING"),
                    AppContext.TryGetSwitch("System.IO.DisableFileLocking", out var disabled) ? disabled : null))
            {
                int locked;
                do
                {
                    locked = flock(handle, LockShared | LockWithoutWaiting);
                    error = Marshal.GetLastPInvokeError();
                }
                while (locked < 0 && error == Interrupted);
                if (locked < 0 && error == wouldBlock)
                    throw new IOException("another process holds it with no reading shared.");
            }

            return new FileStream(handle, FileAccess.Read, bufferSize: 4096, handle.IsAsync);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Whether .NET's own setting turns file locks off, read as .NET reads it: the environment variable
    /// <c>DOTNET_SYSTEM_IO_DISABLEFILELOCKING</c> where it says yes or no, and otherwise the switch
    /// <c>System.IO.DisableFileLocking</c>, null when it is not set.
    /// </summary>
    internal static bool LockingDisabled(string? variable, bool? @switch)
    {
        if (variable == "1" || string.Equals(variable, bool.TrueString, StringComparison.OrdinalIgnoreCase))
            return true;
        if (variable == "0" || string.Equals(variable, bool.FalseString, StringComparison.OrdinalIgnoreCase))
            return false;
        return @switch ?? false;
    }

    // open(2) with no third argument, which it reads only when it creates a file.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int flock(SafeFileHandle file, int operation);

    // fcntl(2) declares its third argument as a variable one. Linux, and macOS on x64, pass a variable argument as
    // they pass any other. macOS on arm64 passes one on the stack, where an argument goes once the eight registers
    // for arguments are full: so there six arguments that are not read fill the registers before it.
    private static bool OnStack => OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fcntl(int descriptor, int command, nint argument);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fcntl(
        int descriptor, int command, nint unread2, nint unread3, nint unread4, nint unread5, nint unread6, nint unread7, nint argument);
}
