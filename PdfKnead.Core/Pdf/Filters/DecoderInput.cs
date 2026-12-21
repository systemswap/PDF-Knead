using System.Buffers;

namespace PdfKnead.Core.Pdf.Filters;

/// <summary>
/// The compressed input of a decoder of the .NET base class library (Deflate, Brotli), counted as it is handed out, so that the bytes decoded
/// before damage can be recovered (<see cref="Salvage"/>).
/// </summary>
/// <remarks>
/// Those decoders write into the caller's buffer, and when they meet damage in the same call they throw without saying how many bytes they
/// wrote: a stored block of 21 bytes followed by a block of type 11 gave no data at all, although RFC 1951, 3.2.3 decodes everything before
/// the damage and S-A A09 keeps it (docs/FEHLERGEDAECHTNIS.md, No. 1426). The Brotli decoder holds decoded bytes back as well and loses
/// more than the failing read asked for. Fed one byte at a time, a decoder hands back what each byte completes before the next one can show
/// the damage: <see cref="Again"/> is such an input, in large pieces up to shortly before the damage. Reads of a decoder ask for at most
/// <see cref="ReadSize"/> bytes, so that the input handed out up to the last read that returned data lies shortly before the damage.
/// </remarks>
internal sealed class DecoderInput : Stream
{
    private readonly byte[] _data;
    private readonly int _offset;
    private readonly int _count;

    /// <summary>The most output one read of a decoder asks for: it bounds the input <see cref="Again"/> feeds one byte at a time.</summary>
    internal const int ReadSize = 64 << 10;

    /// <summary>The most input <see cref="Again"/> feeds one byte at a time: one call of the decoder per byte, and a stream of empty
    /// blocks needs much input for little output; beyond it the data stop there, all of them before the damage.</summary>
    private const int MaxTrickle = 1 << 20;

    /// <summary>Input a decoder may have taken without decoding it yet, beyond its own buffer (the bits it holds ahead).</summary>
    private const int HeldAhead = 16;

    private int _at;
    private int _largest;
    private int _confirmedAt;
    private int _trickleFrom = int.MaxValue;
    private int _end;

    /// <summary>The input of a decoder: <paramref name="count"/> bytes of <paramref name="data"/> from <paramref name="offset"/>.</summary>
    /// <param name="data">The compressed data.</param>
    /// <param name="offset">Where the input begins.</param>
    /// <param name="count">Its length.</param>
    public DecoderInput(byte[] data, int offset, int count)
    {
        (_data, _offset, _count, _end) = (data, offset, count, count);
    }

    /// <summary>Notes that a read of the decoder returned data: the damage, if any comes, lies behind the input handed out so far less
    /// the largest piece the decoder took at once (what it holds unread is never more).</summary>
    public void Confirm() => _confirmedAt = _at;

    /// <summary>
    /// Decodes the data once more after damage and writes the bytes that follow the <paramref name="confirmed"/> ones, up to the damage,
    /// into <paramref name="room"/>: those the failing read wrote without counting them.
    /// </summary>
    /// <param name="open">Opens the decoder over its input, as for the first pass.</param>
    /// <param name="isDamage">Whether an exception of the decoder means damaged data.</param>
    /// <param name="confirmed">The bytes the first pass counted.</param>
    /// <param name="room">Where the bytes after them go: as large as the failing read asked for, or smaller.</param>
    /// <returns>The number of bytes written into <paramref name="room"/>.</returns>
    public int Salvage(Func<Stream, Stream> open, Func<Exception, bool> isDamage, long confirmed, Span<byte> room)
    {
        var again = Again();
        var scratch = ArrayPool<byte>.Shared.Rent(ReadSize);
        var got = 0;
        try
        {
            using var decoder = open(again);
            for (var skip = confirmed; skip > 0;)
            {
                var read = decoder.Read(scratch, 0, (int)Math.Min(scratch.Length, skip));
                if (read == 0) return 0;
                skip -= read;
            }
            while (got < room.Length)
            {
                var read = decoder.Read(room[got..]);
                if (read == 0) break;
                got += read;
            }
        }
        catch (Exception e) when (isDamage(e))
        {
            // the damage again, now behind every byte before it
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
        return got;
    }

    /// <summary>
    /// The same input once more for a decoder after damage: in large pieces up to shortly before the damage, one byte at a time from there,
    /// so that the decoder hands back every byte before the damage.
    /// </summary>
    /// <returns>A new input over the same data.</returns>
    public DecoderInput Again()
    {
        var from = Math.Max(0, _confirmedAt - _largest - HeldAhead);
        return new DecoderInput(_data, _offset, _count) { _trickleFrom = from, _end = (int)Math.Min(_count, (long)from + MaxTrickle) };
    }

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        var n = Math.Min(buffer.Length, _end - _at);
        if (n <= 0) return 0;
        n = _at >= _trickleFrom ? 1 : Math.Min(n, _trickleFrom - _at);
        _data.AsSpan(_offset + _at, n).CopyTo(buffer);
        _at += n;
        _largest = Math.Max(_largest, n);
        return n;
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int index, int length) => Read(buffer.AsSpan(index, length));

    /// <inheritdoc/>
    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => _count;

    /// <inheritdoc/>
    public override long Position
    {
        get => _at;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override void Flush()
    {
    }

    /// <inheritdoc/>
    public override long Seek(long position, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int index, int length) => throw new NotSupportedException();
}
