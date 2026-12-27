using System;
using System.IO;
using Xunit;
using ZstdSharp;

namespace CorpusTests.SelfTests;

public class SeekableZstdStreamTests
{
    private const int FrameSize = 10_000;

    private static byte[] MakeContent(int length)
    {
        var data = new byte[length];
        new Random(1234).NextBytes(data);
        int zeros = Math.Min(25_000, length / 3);
        Array.Clear(data, length / 4, zeros); // zero run spanning several frames
        return data;
    }

    internal static byte[] Seekable(byte[] content, bool checksum = false)
    {
        using var file = new MemoryStream();
        using var compressor = new Compressor(3);
        var sizes = new System.Collections.Generic.List<(int C, int D)>();
        for (int pos = 0; pos < content.Length; pos += FrameSize)
        {
            int n = Math.Min(FrameSize, content.Length - pos);
            byte[] frame = compressor.Wrap(content.AsSpan(pos, n)).ToArray();
            file.Write(frame, 0, frame.Length);
            sizes.Add((frame.Length, n));
        }

        int entry = checksum ? 12 : 8;
        using var w = new BinaryWriter(file);
        w.Write(0x184D2A5Eu);
        w.Write((uint)(sizes.Count * entry + 9));
        foreach (var (c, d) in sizes)
        {
            w.Write((uint)c);
            w.Write((uint)d);
            if (checksum)
            {
                w.Write(0u);
            }
        }

        w.Write((uint)sizes.Count);
        w.Write((byte)(checksum ? 0x80 : 0));
        w.Write(0x8F92EAB1u);
        return file.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomReadsMatchOriginal(bool checksum)
    {
        byte[] content = MakeContent(123_457);
        using var stream = new SeekableZstdStream(new MemoryStream(Seekable(content, checksum)));

        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(content.Length, stream.Length);

        var rnd = new Random(99);
        for (int i = 0; i < 300; i++)
        {
            int offset = rnd.Next(content.Length);
            int count = rnd.Next(1, 30_000);
            var buffer = new byte[count];
            stream.Position = offset;
            int read = 0, n;
            while (read < count && (n = stream.Read(buffer, read, count - read)) > 0)
            {
                read += n;
            }

            int expected = Math.Min(count, content.Length - offset);
            Assert.Equal(expected, read);
            Assert.True(content.AsSpan(offset, expected).SequenceEqual(buffer.AsSpan(0, expected)));
        }

        stream.Seek(-5, SeekOrigin.End);
        Assert.Equal(content.Length - 5, stream.Position);
        Assert.Equal(5, stream.Read(new byte[10], 0, 10));
        Assert.Equal(0, stream.Read(new byte[10], 0, 10));
    }

    [Fact]
    public void PlainZstdFrameWithoutSeekTableIsRejected()
    {
        using var compressor = new Compressor(3);
        byte[] plain = compressor.Wrap(MakeContent(50_000)).ToArray();

        var e = Assert.Throws<InvalidDataException>(() => new SeekableZstdStream(new MemoryStream(plain)));
        Assert.Contains("seek table", e.Message);
    }

    [Fact]
    public void SeekTableSizesThatDoNotAddUpAreRejected()
    {
        byte[] file = Seekable(MakeContent(25_000));
        file[0] ^= 0xFF; // damage the first frame's start so the sizes no longer fit? sizes are unchanged; instead insert a stray byte
        // A stray leading byte: the frame sizes no longer add up to where the seek table starts.
        byte[] shifted = new byte[file.Length + 1];
        Array.Copy(file, 0, shifted, 1, file.Length);

        var e = Assert.Throws<InvalidDataException>(() => new SeekableZstdStream(new MemoryStream(shifted)));
        Assert.Contains("add up", e.Message);
    }
}
