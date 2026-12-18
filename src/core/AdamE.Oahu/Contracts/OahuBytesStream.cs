namespace AdamE.Oahu;

// The stream OahuBytes.OpenRead returns: read-only and seekable, over the value's own array.
//
// It is not a MemoryStream. A MemoryStream's CopyTo, CopyToAsync and WriteTo pass its own array to the destination's
// Write, so a destination that changes the buffer it is given to write would change the value. Here every byte leaves
// by being copied into a buffer of the caller's. No transfer is overridden, so Stream's own CopyTo and CopyToAsync
// read into a buffer they rent and write that.
internal sealed class OahuBytesStream(byte[] bytes) : Stream
{
    // May be past the end, as a MemoryStream's may: a read there gives no bytes.
    private int _position;
    private bool _disposed;

    public override bool CanRead => !_disposed;

    public override bool CanSeek => !_disposed;

    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return bytes.Length;
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _position;
        }

        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, int.MaxValue);
            _position = (int)value;
        }
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var count = Math.Min(bytes.Length - _position, buffer.Length);
        if (count <= 0)
            return 0;

        bytes.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int ReadByte()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _position < bytes.Length ? bytes[_position++] : -1;
    }

    // The bytes are in memory, so a read completes before it returns. A read of a disposed stream fails in the task it
    // returns, as a MemoryStream's does, and not at the call.
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);

        return _disposed ? ValueTask.FromException<int>(Disposed()) : new(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<int>(cancellationToken);

        return _disposed ? Task.FromException<int>(Disposed()) : Task.FromResult(Read(buffer.AsSpan(offset, count)));
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var from = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => bytes.Length,
            _ => throw new ArgumentException("The origin is not a SeekOrigin.", nameof(origin)),
        };

        // The two checks keep the new position from 0 to int.MaxValue, and neither can overflow.
        if (offset < -from)
            throw new IOException("The position cannot be moved to before the start of the stream.");

        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, int.MaxValue - from);
        _position = (int)(from + offset);
        return _position;
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;

    public override void SetLength(long value) => throw new NotSupportedException("The stream is read-only.");

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("The stream is read-only.");

    private ObjectDisposedException Disposed() => new(GetType().FullName);

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }
}
