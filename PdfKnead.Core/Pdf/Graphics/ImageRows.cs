using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Graphics;

/// <summary>
/// Reads the raw data of an image row by row without holding the whole decoded stream in
/// memory: unfiltered or Flate (also with a PNG or TIFF predictor). For large images (scans,
/// plans) and large masks, so that memory use stays at one row.
/// </summary>
internal sealed class ImageRows : IRowSource, IDisposable
{
    private readonly Stream? _stream;
    private readonly byte[]? _data;
    private long _offset;
    private readonly int _rowBytes;
    private readonly int _predictor;
    private readonly int _bpp;
    private readonly byte[] _previous;
    private readonly byte[] _filtered;
    private readonly PdfDocument? _doc;
    private readonly byte[]? _zlib;
    private readonly DecoderInput? _input;
    private long _produced;
    private uint _adler = 1;
    private bool _ended;
    private bool _truncated;

    /// <summary>At most this many bytes behind the rows read are unpacked on <see cref="Dispose"/> to reach the Adler-32 sum: a reader
    /// that stops early (a part of the image) does not unpack the rest.</summary>
    private const int MaxTail = 64 << 10;

    private ImageRows(Stream? stream, byte[]? data, int rowBytes, int predictor, int bpp, PdfDocument? doc = null, byte[]? zlib = null,
        DecoderInput? input = null)
    {
        _stream = stream;
        _input = input;
        _data = data;
        _doc = doc;
        _zlib = zlib;
        _rowBytes = rowBytes;
        _predictor = predictor;
        _bpp = bpp;
        _previous = new byte[predictor >= 10 ? rowBytes : 0];
        _filtered = new byte[predictor >= 10 ? rowBytes + 1 : 0];
    }

    /// <summary>
    /// The data ended too early or was damaged (the rest is filled with 0). Damage of a Flate stream is reported to the document as the whole
    /// stream reports it (<see cref="PdfDocument.DecodeStream"/>) — the header, the Deflate data, a predictor value Table 8 of ISO 32000-2 does
    /// not assign, a row tag Table 9 does not know and the Adler-32 sum (RFC 1950, 2.3), checked where the end of the stream is reached:
    /// before, the rows reported nothing and never checked the sum, so a large image with damaged data showed without a note
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1411).
    /// </summary>
    public bool Truncated
    {
        get => _truncated;
        private set
        {
            if (value && !_truncated)
            {
                _doc?.AddProblem(Tr.T("Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar."));
                Filters.DamageTrace.Note();
            }
            _truncated |= value;
        }
    }

    /// <summary>
    /// Row reader for an image data stream; null if the filter chain is not suitable for it
    /// (the caller then decodes the whole stream).
    /// </summary>
    public static ImageRows? Open(PdfDocument doc, PdfStream stream, int rowBytes)
    {
        var chain = StreamFilters.Chain(stream.Dictionary);
        if (chain.Count == 0) return new ImageRows(null, doc.GetRawStreamData(stream), rowBytes, 1, 1);
        if (chain.Count != 1 || chain[0].Name != "FlateDecode") return null;

        var parms = chain[0].Parms;
        // the predictor and the zlib header by the same rules as the whole stream (docs/FEHLERGEDAECHTNIS.md, No. 937, 938)
        var (predictor, valid) = Predictor.Of(parms);
        var bpp = 1;
        if (predictor > 1)
        {
            // the values of ISO 32000-2, Table 8 by the same rule as the whole stream (No. 1007): out of range, the whole stream decodes them
            if (Predictor.Parameters(parms) is not { Valid: true } p) return null;
            var (colors, bits, columns) = (p.Colors, p.Bits, p.Columns);
            // the predictor must match the image row, TIFF only with 8 bits; otherwise decode the whole stream instead
            if ((long)colors * bits * columns + 7 >> 3 != rowBytes) return null;
            if (predictor == 2 && bits != 8) return null;
            bpp = Math.Max(1, (colors * bits + 7) / 8);
            if (predictor == 2) bpp = colors;
        }

        var raw = doc.GetRawStreamData(stream);
        // an empty stream: no rows and no damage, as the whole stream reads it (S-A A313)
        if (raw.Length == 0) return new ImageRows(null, [], rowBytes, 1, 1, doc);
        var skip = Flate.DataStart(raw, out var unusual);
        if (skip < 0) return new ImageRows(null, [], rowBytes, 1, 1, doc) { Truncated = true };
        var input = new DecoderInput(raw, skip, raw.Length - skip);
        return new ImageRows(Flate.Open(input), null, rowBytes, predictor, bpp, doc, raw, input) { Truncated = !valid || unusual };
    }

    /// <summary>
    /// Reads the next row into the first row-length bytes of <paramref name="row"/>; false if no more data arrived. A last row the data do not
    /// fill is reversed as far as its bytes go, as the whole stream reverses it, and its missing bytes stay 0 (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1414; S-A A314); the image lacks them, which <see cref="Truncated"/> reports.
    /// </summary>
    public bool Read(Span<byte> row)
    {
        row = row[.._rowBytes];
        if (_predictor >= 10)
        {
            var got = Fill(_filtered);
            if (got == 0) return false;
            _filtered.AsSpan(1, _rowBytes).CopyTo(row);
            if (!Predictor.PngRow(_filtered[0], row, _previous, _bpp)) Truncated = true;   // a tag ISO 32000-2, Table 9 does not know (No. 1009, S-A A118)
            row[Math.Max(0, got - 1)..].Clear();
            row.CopyTo(_previous);
            return true;
        }
        var have = Fill(row);
        if (have == 0) return false;
        if (_predictor == 2)
            for (var i = _bpp; i < have; i++) row[i] += row[i - _bpp];
        return true;
    }

    /// <summary>Fills the buffer; missing bytes become 0. Returns the number of bytes actually read.</summary>
    private int Fill(Span<byte> buffer)
    {
        var got = 0;
        if (_data is not null)
        {
            var available = (int)Math.Clamp(_data.Length - _offset, 0, buffer.Length);
            _data.AsSpan((int)_offset, available).CopyTo(buffer);
            _offset += available;
            got = available;
        }
        else
        {
            var asked = 0;
            try
            {
                while (got < buffer.Length && !_ended)
                {
                    asked = Math.Min(buffer.Length - got, DecoderInput.ReadSize);
                    var read = _stream!.Read(buffer.Slice(got, asked));
                    if (read == 0) End();
                    got += read;
                    _produced += read;
                    _input?.Confirm();
                }
            }
            catch (InvalidDataException)
            {
                Truncated = true;
                _ended = true;
                // the bytes of the failing read up to the damage, as the whole stream keeps them (S-A A09; docs/FEHLERGEDAECHTNIS.md, No. 1426)
                if (_input is not null)
                    got += _input.Salvage(Flate.Open, static e => e is InvalidDataException, _produced, buffer.Slice(got, asked));
            }
            _adler = Flate.Adler32(buffer[..got], _adler);
        }
        if (got < buffer.Length)
        {
            if (got > 0) Truncated = true;
            buffer[got..].Clear();
        }
        return got;
    }

    /// <summary>The end of the Deflate data: the Adler-32 sum of all unpacked bytes must follow (RFC 1950, 2.2, as for the whole stream,
    /// S-A A71, S-A A108).</summary>
    private void End()
    {
        _ended = true;
        if (_zlib is not null && !Flate.Checked(_zlib, _adler)) Truncated = true;
    }

    /// <summary>Unpacks up to <see cref="MaxTail"/> bytes behind the rows read to check the sum where the end is that near, then releases
    /// the stream.</summary>
    public void Dispose()
    {
        if (_stream is not null && !_ended)
        {
            var tail = new byte[4096];
            try
            {
                for (var left = MaxTail; left > 0 && !_ended; left -= tail.Length)
                {
                    var read = _stream.Read(tail);
                    if (read == 0) End();
                    else _adler = Flate.Adler32(tail.AsSpan(0, read), _adler);
                }
            }
            catch (InvalidDataException)
            {
                Truncated = true;
            }
        }
        _stream?.Dispose();
    }
}
