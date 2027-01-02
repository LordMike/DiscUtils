using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;

namespace CorpusTests;

/// <summary>
/// reading-now-&lt;format&gt;.txt beside the test assembly: a line for each disk that is being read, with the operation and the path. A stack overflow ends the test run
/// without a word about the disk, and then the file is still there. A run that ends by itself removes it, and the
/// next one keeps it as reading-now-&lt;format&gt;.last.txt. The file is mapped into memory: a call of the system for each operation would take longer than
/// most operations of a reader, and count as its time.
/// </summary>
internal sealed class ReadingNow : IDisposable
{
    private const int LineBytes = 1024;

    /// <summary>Far more than the disks that are read at once, with the stuck ones.</summary>
    private const int Lines = 256;

    private static readonly object Lock = new();
    private static readonly SortedSet<int> Free = [];
    private static MemoryMappedViewAccessor? _file;
    private static int _lines;

    private readonly string _fixture;
    private readonly int _line;

    private ReadingNow(string fixture, int line) => (_fixture, _line) = (fixture, line);

    /// <summary>The file of a format: the test projects share a folder.</summary>
    internal static string FileOf(string format) => Path.Combine(AppContext.BaseDirectory, $"reading-now-{format}.txt");

    /// <summary>A line for a disk, until it is disposed.</summary>
    public static ReadingNow Of(Fixture fixture)
    {
        lock (Lock)
        {
            if (_file is null)
            {
                // A process has the tests of one format.
                var path = FileOf(fixture.Set.Format);
                if (File.Exists(path) && File.ReadAllText(path).Trim().Length > 0)
                {
                    File.Move(path, Path.ChangeExtension(path, ".last.txt"), true);
                }

                var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                file.Write(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(new string(' ', LineBytes - 1) + "\n", Lines))));
                file.Flush();
                var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
                _file = map.CreateViewAccessor(0, Lines * LineBytes);
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    // A file that is mapped cannot be deleted.
                    _file.Dispose();
                    map.Dispose();
                    File.Delete(path);
                };
            }

            var line = Free.Count > 0 ? Free.Min : _lines++;
            Free.Remove(line);
            return new(fixture.Name, line);
        }
    }

    /// <summary>Says what is done next. The line is with the system when this returns, and stays when the process ends.</summary>
    public void Is(string operation, string path) => Write($"{_fixture} {operation} {HalfSurrogates.Escape(path)}");

    /// <summary>Gives the line back.</summary>
    public void Dispose()
    {
        Write("");
        lock (Lock)
        {
            Free.Add(_line);
        }
    }

    private void Write(string text)
    {
        var bytes = new byte[LineBytes];
        bytes.AsSpan().Fill((byte)' ');
        bytes[^1] = (byte)'\n';
        Encoding.UTF8.GetEncoder().Convert(text, bytes.AsSpan(0, LineBytes - 1), true, out _, out _, out _);
        _file!.WriteArray((long)(_line % Lines) * LineBytes, bytes, 0, LineBytes);
    }
}
