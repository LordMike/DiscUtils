using System;
using System.Collections.Generic;
using System.IO;
using ZstdSharp;

namespace CorpusTests;

/// <summary>
/// A read-only, seekable stream over a file in the zstd seekable format: independent zstd frames followed by a seek table in a trailing
/// skippable frame (magic 0x184D2A5E) whose last 9 bytes are the footer (frame count, descriptor byte, magic 0x8F92EAB1). A read decompresses
/// only the frames it touches; the most recently used few are kept decompressed.
/// </summary>
internal sealed class SeekableZstdStream : Stream
{
    private const uint SkippableMagic = 0x184D2A5E;
    private const uint SeekableMagic = 0x8F92EAB1;
    private const int FooterSize = 9;
    // Eight 4 MiB frames (32 MiB) hold nine in ten corpus images whole once read.
    private const int CacheFrames = 8;

    private readonly Stream _inner;
    private readonly bool _ownsInner;
    private readonly long[] _compressedStart;   // frame i occupies [_compressedStart[i], _compressedStart[i + 1]) in the file
    private readonly long[] _decompressedStart; // frame i holds [_decompressedStart[i], _decompressedStart[i + 1]) of the content
    private readonly Decompressor _decompressor = new();
    private readonly LinkedList<(int Frame, byte[] Data)> _cache = new();
    private long _position;

    public SeekableZstdStream(Stream inner, bool ownsInner = true)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _ownsInner = ownsInner;
        try
        {
            (_compressedStart, _decompressedStart) = ReadSeekTable(inner);
        }
        catch
        {
            if (ownsInner)
            {
                inner.Dispose();
            }
            throw;
        }
    }

    public SeekableZstdStream(string path) : this(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16), true)
    {
    }

    private static (long[] Compressed, long[] Decompressed) ReadSeekTable(Stream s)
    {
        long fileLength = s.Length;
        if (fileLength < 8 + FooterSize)
        {
            throw new InvalidDataException($"Not a zstd seekable file: {fileLength} bytes is too short for a seek table.");
        }

        var footer = new byte[FooterSize];
        ReadExactAt(s, fileLength - FooterSize, footer);
        uint magic = BitConverter.ToUInt32(footer, 5);
        if (magic != SeekableMagic)
        {
            throw new InvalidDataException($"Not a zstd seekable file: the last 4 bytes are 0x{magic:X8}, not the seekable magic 0x{SeekableMagic:X8} (no seek table).");
        }

        uint frameCount = BitConverter.ToUInt32(footer, 0);
        byte descriptor = footer[4];
        if ((descriptor & 0x7C) != 0)
        {
            throw new InvalidDataException($"Seek table descriptor 0x{descriptor:X2} has reserved bits set.");
        }

        int entrySize = (descriptor & 0x80) != 0 ? 12 : 8;
        long tableBytes = (long)frameCount * entrySize;
        long frameSize = 8 + tableBytes + FooterSize; // skippable header + entries + footer
        long skippableStart = fileLength - frameSize;
        if (skippableStart < 0)
        {
            throw new InvalidDataException($"Seek table claims {frameCount} frames ({frameSize} bytes) but the file is only {fileLength} bytes.");
        }

        var header = new byte[8];
        ReadExactAt(s, skippableStart, header);
        uint skipMagic = BitConverter.ToUInt32(header, 0);
        uint skipSize = BitConverter.ToUInt32(header, 4);
        if (skipMagic != SkippableMagic)
        {
            throw new InvalidDataException($"Seek table frame at {skippableStart} has magic 0x{skipMagic:X8}, not 0x{SkippableMagic:X8}.");
        }

        if (skipSize != tableBytes + FooterSize)
        {
            throw new InvalidDataException($"Seek table frame size {skipSize} does not match {frameCount} entries of {entrySize} bytes plus the footer ({tableBytes + FooterSize}).");
        }

        var table = new byte[tableBytes];
        ReadExactAt(s, skippableStart + 8, table);

        var compressed = new long[frameCount + 1];
        var decompressed = new long[frameCount + 1];
        for (int i = 0; i < frameCount; i++)
        {
            uint c = BitConverter.ToUInt32(table, i * entrySize);
            uint d = BitConverter.ToUInt32(table, i * entrySize + 4);
            compressed[i + 1] = compressed[i] + c;
            decompressed[i + 1] = decompressed[i] + d;
        }

        if (compressed[frameCount] != skippableStart)
        {
            throw new InvalidDataException($"The seek table's compressed frame sizes add up to {compressed[frameCount]} bytes, but the seek table starts at {skippableStart}.");
        }

        return (compressed, decompressed);
    }

    private static void ReadExactAt(Stream s, long offset, byte[] buffer)
    {
        s.Position = offset;
        int done = 0;
        while (done < buffer.Length)
        {
            int n = s.Read(buffer, done, buffer.Length - done);
            if (n <= 0)
            {
                throw new InvalidDataException($"Unexpected end of file reading {buffer.Length} bytes at {offset}.");
            }

            done += n;
        }
    }

    private byte[] GetFrame(int frame)
    {
        for (var node = _cache.First; node != null; node = node.Next)
        {
            if (node.Value.Frame == frame)
            {
                _cache.Remove(node);
                _cache.AddFirst(node);
                return node.Value.Data;
            }
        }

        long size = _compressedStart[frame + 1] - _compressedStart[frame];
        int expected = checked((int)(_decompressedStart[frame + 1] - _decompressedStart[frame]));
        var compressed = new byte[size];
        ReadExactAt(_inner, _compressedStart[frame], compressed);

        byte[] data;
        try
        {
            data = _decompressor.Unwrap(compressed).ToArray();
        }
        catch (Exception e) when (e is not InvalidDataException)
        {
            throw new InvalidDataException($"Frame {frame} (at {_compressedStart[frame]}) does not decompress: {e.Message}", e);
        }

        if (data.Length != expected)
        {
            throw new InvalidDataException($"Frame {frame} decompressed to {data.Length} bytes, the seek table says {expected}.");
        }

        _cache.AddFirst((frame, data));
        if (_cache.Count > CacheFrames)
        {
            _cache.RemoveLast();
        }

        return data;
    }

    private int FrameAt(long offset)
    {
        // Last frame i with _decompressedStart[i] <= offset (empty frames are skipped by taking the last such).
        int lo = 0, hi = _decompressedStart.Length - 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if (_decompressedStart[mid] <= offset)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return lo;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (buffer == null)
        {
            throw new ArgumentNullException(nameof(buffer));
        }

        if (offset < 0 || count < 0 || offset > buffer.Length - count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        int total = 0;
        while (count > 0 && _position < Length)
        {
            int frame = FrameAt(_position);
            byte[] data = GetFrame(frame);
            int inFrame = (int)(_position - _decompressedStart[frame]);
            int n = Math.Min(count, data.Length - inFrame);
            Buffer.BlockCopy(data, inFrame, buffer, offset, n);
            offset += n;
            count -= n;
            total += n;
            _position += n;
        }

        return total;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _decompressedStart[_decompressedStart.Length - 1];

    public override long Position
    {
        get => _position;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        Position = target;
        return target;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _decompressor.Dispose();
            _cache.Clear();
            if (_ownsInner)
            {
                _inner.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
