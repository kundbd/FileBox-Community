using System.Formats.Tar;
using SharpCompress.Common;
using SharpCompress.Common.Options;

namespace UnZipTool.Core.IO;

/// <summary>Expose decoded TAR metadata through the existing entry validation/writing contract.</summary>
internal sealed class TarEntryInfo(TarEntry entry, IReaderOptions options) : IEntry
{
    public CompressionType CompressionType => CompressionType.None;
    public DateTime? ArchivedTime => null;
    public long CompressedSize => entry.Length;
    public long Crc => 0;
    public DateTime? CreatedTime => null;
    public string Key => entry.Name;
    public string? LinkTarget => entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink
        ? entry.LinkName : null;
    public bool IsDirectory => entry.EntryType == TarEntryType.Directory;
    public bool IsEncrypted => false;
    public bool IsSplitAfter => false;
    public bool IsSolid => false;
    public int VolumeIndexFirst => 0;
    public int VolumeIndexLast => 0;
    public DateTime? LastAccessedTime => null;
    public DateTime? LastModifiedTime => entry.ModificationTime.UtcDateTime;
    public long Size => entry.Length;
    public int? Attrib => null;
    public IReaderOptions Options => options;
}
