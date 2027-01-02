using System.Collections.Generic;
using System.IO;
using DiscUtils;
using DiscUtils.Setup;

namespace CorpusTests.Vmdk;

/// <summary>VMDK.</summary>
public sealed class VmdkFormat : ContainerFormat
{
    // The reader opens a parent through the registry of disk types, as it does for a program that has registered the format. Without this
    // each disk with a parent ends in a NullReferenceException.
    static VmdkFormat() => SetupHelper.RegisterAssembly(typeof(DiscUtils.Vmdk.Disk).Assembly);

    /// <inheritdoc />
    public override string Name => "vmdk";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("past-end", "a read that begins after the end of a disk throws, and does not give 0 bytes as other streams do", Defect: true),
        new("parent_chain", "a layer gives no path, so the files of a chain cannot be told; which parent was taken shows in the content only", Defect: true),
    ];

    /// <inheritdoc />
    protected override VirtualDisk Open(string path) => new DiscUtils.Vmdk.Disk(path, FileAccess.Read);

    /// <inheritdoc />
    protected override VirtualDisk Open(DiscFileSystem files, string path) => new DiscUtils.Vmdk.Disk(files, path, FileAccess.Read);
}
