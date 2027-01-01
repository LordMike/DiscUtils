using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CorpusTests;

/// <summary>
/// reading-now-&lt;format&gt;.txt beside the test assembly: a line for each disk that is being read, with the operation and the path. A stack overflow ends the test run
/// without a word about the disk, and then the file is still there. A run that ends by itself removes it, and the
/// next one keeps it as reading-now-&lt;format&gt;.last.txt.
/// </summary>
internal sealed class ReadingNow : IDisposable
{
    private const int LineBytes = 1024;

    private static readonly object Lock = new();
    private static readonly SortedSet<int> Free = [];
    private static FileStream? _file;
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

                _file = new(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(path);
            }

            var line = Free.Count > 0 ? Free.Min : _lines++;
            Free.Remove(line);
            return new(fixture.Name, line);
        }
    }

    /// <summary>Says what is done next. The line is with the system when this returns.</summary>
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
        RandomAccess.Write(_file!.SafeFileHandle, bytes, (long)_line * LineBytes);
    }
}
