using System;
using System.Collections.Generic;
using System.Globalization;
using DiscUtils.Udf;

namespace CorpusTests.Udf;

/// <summary>UDF.</summary>
public sealed class UdfFormat : FileSystemFormat<UdfReader>
{
    private static readonly TimeSpan Millisecond = TimeSpan.FromMilliseconds(1);

    /// <inheritdoc />
    public override string Name => "udf";

    /// <inheritdoc />
    protected override bool HasLocalTimes => true;

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("mtime", "the reader drops the microseconds", Millisecond, Defect: true),
        new("atime", "the reader drops the microseconds", Millisecond, Defect: true),
        new("btime", "the reader drops the microseconds", Millisecond, Defect: true),
        new("ctime", "no API returns the change time"),
        new("target", "no public member returns the target of a link"),
    ];

    /// <inheritdoc />
    // The block size is the medium's, which an image does not tell. Linux was told it too.
    protected override Func<UdfReader> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        var blockSize = int.Parse(fixture.NeedMountOption("bs"), CultureInfo.InvariantCulture);
        return () => new(volume, blockSize);
    }
}
