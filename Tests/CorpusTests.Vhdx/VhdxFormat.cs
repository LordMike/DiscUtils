using System.IO;
using DiscUtils;

namespace CorpusTests.Vhdx;

/// <summary>VHDX.</summary>
public sealed class VhdxFormat : ContainerFormat
{
    /// <inheritdoc />
    public override string Name => "vhdx";

    /// <inheritdoc />
    protected override VirtualDisk Open(string path) => new DiscUtils.Vhdx.Disk(path, FileAccess.Read);

    /// <inheritdoc />
    protected override VirtualDisk Open(DiscFileSystem files, string path) => new DiscUtils.Vhdx.Disk(files, path, FileAccess.Read);
}
