using System;
using System.Collections.Generic;

namespace CorpusTests;

/// <summary>
/// A part of the reading of a fixture that has a test, known failures and a time limit of its own. All stages share the opened disk and what
/// is cached of its file. Each opens the volume anew, so that none sees what the reader kept from another, but for one that only asks the first reader for a few values. The ordinary reading comes first.
/// </summary>
/// <remarks>
/// To add one: a format gives it to <see cref="Observation.AddStage" />, with a quick one before a slow one. What it writes with
/// <see cref="Observation.Say" /> comes back in <see cref="Answer.Stages" />. Then it needs a result in <see cref="FixtureResult" /> and a theory
/// in <see cref="CorpusTest{TFormat}" />, as <see cref="OtherOrders" /> and <see cref="Space" /> have: a <see cref="StageResult" />, and a list in <see cref="StageBaseline" />.
/// </remarks>
/// <param name="Name">Its name, which is also the operation of its events. One word.</param>
/// <param name="Run">Does it with a new reader, and ends when the time that it is given is up. One that does not is ended from outside.</param>
/// <param name="OnFirst">Whether it has the reader of the ordinary reading. It has to come before the others, and that reader is let go after it.</param>
internal sealed record Stage(string Name, Action<object, TimeSpan> Run, bool OnFirst = false)
{
    /// <summary>The ordinary reading.</summary>
    internal const string Read = "read";

    /// <summary>The kind of an event where the time of a stage was up. What it did not come to is not judged.</summary>
    internal const string TimeUp = "time-up";

    /// <summary>The kind of an event where the volume did not open again.</summary>
    internal const string Open = "open";

    /// <summary>The kind of an event where the reader threw and the stage could not go on.</summary>
    internal const string Throws = "throws";

    /// <summary>The kind of an event where the process that was to go on did not start.</summary>
    internal const string NoChild = "no-child";

    /// <summary>Whether an event of this kind ended its stage early. After a hang or crash another process goes on without the file.</summary>
    internal static bool Ends(string kind) => kind is TimeUp or Open or Throws or NoChild;

    /// <summary>How long a stage may take where the disk has no limit of its own.</summary>
    private static readonly TimeSpan DefaultTime = TimeSpan.FromSeconds(30);

    /// <summary>How long each later stage may take. A broken disk's limit is for each of them anew.</summary>
    public static TimeSpan TimeOf(Fixture fixture) => fixture.Limit?.Time ?? DefaultTime;
}

/// <summary>What came of a stage.</summary>
/// <param name="Said">What it wrote with <see cref="Observation.Say" />, as JSON.</param>
/// <param name="Events">What differed, each hang or crash, and what is only told.</param>
/// <param name="IsWhole">Whether it came to its end.</param>
/// <param name="Time">How long it took.</param>
/// <param name="PeakBytes">The most memory that the process was seen to use in it, or 0 when it died.</param>
internal sealed record StageReading(IReadOnlyList<string> Said, IReadOnlyList<ReadEvent> Events, bool IsWhole, TimeSpan Time, long PeakBytes);
