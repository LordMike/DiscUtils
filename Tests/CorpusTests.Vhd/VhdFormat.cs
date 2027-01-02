using System.Collections.Generic;
using System.IO;
using DiscUtils;

namespace CorpusTests.Vhd;

/// <summary>VHD.</summary>
public sealed class VhdFormat : ContainerFormat
{
    /// <inheritdoc />
    public override string Name => "vhd";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("past-end", "a read that begins after the end of a disk throws, and does not give 0 bytes as other streams do", Defect: true),
    ];

    /// <inheritdoc />
    protected override VirtualDisk Open(string path) => new DiscUtils.Vhd.Disk(path, FileAccess.Read);

    /// <inheritdoc />
    protected override VirtualDisk Open(DiscFileSystem files, string path) => new DiscUtils.Vhd.Disk(files, path, FileAccess.Read);
}
