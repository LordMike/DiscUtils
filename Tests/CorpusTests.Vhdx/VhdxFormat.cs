using System.Collections.Generic;
using System.IO;
using DiscUtils;

namespace CorpusTests.Vhdx;

/// <summary>VHDX.</summary>
public sealed class VhdxFormat : ContainerFormat
{
    private const string NoChild = "vhdx-val-parent-017";

    /// <inheritdoc />
    public override string Name => "vhdx";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("parent_chain", $"only for {NoChild}: its listing names the parent file of the folder, and the case is that the disk has no parent"),
    ];

    /// <inheritdoc />
    public override IReadOnlyList<Gap> GapsOf(Fixture fixture) => fixture.Name == NoChild ? Gaps : [];

    /// <inheritdoc />
    protected override VirtualDisk Open(string path) => new DiscUtils.Vhdx.Disk(path, FileAccess.Read);
}
