using System.IO;
using UnZipTool.Core.Models;

namespace UnZipTool.App.ViewModels;

public partial class MainViewModel
{
    public bool IsSevenZip => SelectedFormat == ArchiveWriteFormat.SevenZip;
    public bool CanChooseCompressionLevel => !IsSevenZip;
    public bool CanChooseVolumeSize => CanChooseArchiveFormat && !IsSevenZip;
    public bool CanSetCompressionPassword => !IsSevenZip;
    public bool CanProtectFileNames => !IsSevenZip;
    public string CreateOutputHint => IsSevenZip
        ? "7z 写入：标准档、无密码、不分卷；已存在的目标不会覆盖。"
        : Localization.Get("会把子目录一并打包；同名文件将先询问。");

    partial void OnSelectedFormatChanged(ArchiveWriteFormat oldValue, ArchiveWriteFormat newValue)
    {
        if (newValue == ArchiveWriteFormat.SevenZip)
        {
            if (CompressionPassword is not null || HideFileNames || IsSelfExtracting)
            {
                SelectedFormat = ArchiveWriteFormat.Zip;
                StatusText = "7z 写入暂不支持密码、文件名保护或自解压，请先关闭这些选项。";
                return;
            }
            SelectedLevel = ArchiveCompressionLevel.Normal;
            SelectedVolumeSize = ArchiveVolumeSize.None;
        }
        if (!string.IsNullOrWhiteSpace(DestinationPath))
        {
            var previous = ArchiveWriteFormats.Extension(oldValue);
            if (DestinationPath.EndsWith(previous, StringComparison.OrdinalIgnoreCase))
                DestinationPath = DestinationPath[..^previous.Length] + ArchiveWriteFormats.Extension(newValue);
        }
        foreach (var name in new[] { nameof(IsSevenZip), nameof(CanChooseCompressionLevel), nameof(CanChooseVolumeSize),
            nameof(CanSetCompressionPassword), nameof(CanProtectFileNames), nameof(CreateOutputHint) }) OnPropertyChanged(name);
    }

    partial void OnSelectedLevelChanged(ArchiveCompressionLevel value)
    {
        if (IsSevenZip && value != ArchiveCompressionLevel.Normal) SelectedLevel = ArchiveCompressionLevel.Normal;
    }
    partial void OnSelectedVolumeSizeChanged(ArchiveVolumeSize value)
    {
        if (IsSevenZip && value != ArchiveVolumeSize.None) SelectedVolumeSize = ArchiveVolumeSize.None;
    }
}
