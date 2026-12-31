using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CorpusTests;

/// <summary>What the parent tells the child on its standard input.</summary>
/// <param name="Idle">How long the reader may go without getting on.</param>
/// <param name="Total">How long the child may read. The parent kills it before that, if there still is one.</param>
/// <param name="Skip">The operations that ended an earlier child.</param>
/// <param name="Stages">The later stages to run. Null: all.</param>
/// <param name="Read">What an earlier child read already.</param>
internal sealed record WorkerOrder(TimeSpan Idle, TimeSpan Total, IReadOnlyList<ReadEvent> Skip, IReadOnlyList<string>? Stages = null, IReadOnlyList<ReadContent>? Read = null);

/// <summary>
/// The child process that reads one fixture, so that a reader that hangs or dies costs an object and not the test run. It writes to its
/// standard output, line by line: <c>@</c> with each operation before it runs, <c>&amp;</c> with a second object of it, a JSON object for the volume and for each object,
/// <c>!</c> with an event, lines with <c>#</c> where a <see cref="Stage" /> begins or ends, <c>=</c> with what one says, and at the end <c># done</c>. It judges nothing.
/// </summary>
public static class CorpusWorker
{
    internal const string Switch = "--corpus-worker";

    /// <summary>The exit code after a hang.</summary>
    internal const int Hung = 3;

    /// <summary>The exit code when the time was up.</summary>
    internal const int TimedOut = 5;

    /// <summary>The exit code when the test itself failed, and not the reader.</summary>
    internal const int Failed = 4;

    /// <summary>Reads one fixture with a format of the assembly <paramref name="tests" />.</summary>
    public static int Run(string[] args, Assembly tests)
    {
        if (args is not [Switch, var formatName, var fixtureName])
        {
            Console.Error.WriteLine($"This is a test assembly: run it with dotnet test. (Its tests start it as {Switch} <format> <fixture>.)");
            return Failed;
        }

        try
        {
            NoCrashDialogs();
            var order = HalfPairs.FromJson<WorkerOrder>(Console.In.ReadToEnd());
            var format = tests.GetTypes()
                .Where(type => type is { IsAbstract: false, IsGenericTypeDefinition: false } && type.IsAssignableTo(typeof(ICorpusFormat)))
                .Select(type => (ICorpusFormat)Activator.CreateInstance(type)!)
                .Single(f => f.Name == formatName);
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            Console.SetOut(TextWriter.Null);
            Read(format, CorpusSet.Locate(formatName)!.Load(fixtureName), order.Skip, output, into => Watch(into, order), order.Stages, order.Read);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return Failed;
        }
    }

    internal static void Read(ICorpusFormat format, Fixture fixture, IReadOnlyList<ReadEvent> skip, TextWriter output, Action<Observation>? watch = null, IReadOnlyList<string>? stages = null,
        IReadOnlyList<ReadContent>? read = null)
    {
        var into = new Observation(format, fixture, skip, output, read);
        using var disks = FixtureDisks.Open(fixture);
        watch?.Invoke(into);
        format.Read(fixture, disks, into);
        into.RunStages(Stage.TimeOf(fixture), stages);
        into.Write(Observation.Done);
    }

    /// <summary>Windows can show a dialog when a process dies, which then waits for a click.</summary>
    private static void NoCrashDialogs()
    {
        if (OperatingSystem.IsWindows())
        {
            const uint failCriticalErrors = 1, noFaultBox = 2, noOpenFileBox = 0x8000;
            SetErrorMode(failCriticalErrors | noFaultBox | noOpenFileBox);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    private static void Watch(Observation into, WorkerOrder order)
    {
        // Reading the listing took its own time.
        into.Progress();
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(100);
                into.SampleMemory();
                var now = Environment.TickCount64;
                if (now - into.LastProgress > order.Idle.TotalMilliseconds)
                {
                    Environment.Exit(Hung);
                }

                if (now - into.StageStart > order.Total.TotalMilliseconds)
                {
                    Environment.Exit(TimedOut);
                }
            }
        })
        { IsBackground = true, Name = "watchdog" }.Start();
    }
}
