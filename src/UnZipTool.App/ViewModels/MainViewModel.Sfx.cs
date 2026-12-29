using System.IO;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.App.ViewModels;

public partial class MainViewModel
{
    private bool _isSelfExtracting;
    public bool IsSelfExtracting
    {
        get => _isSelfExtracting;
        set
        {
            if (_isSelfExtracting == value || IsBusy || value && !CanMakeSelfExtracting) return;
            _isSelfExtracting = value;
            if (value) { HideFileNames = false; SelectedFormat = ArchiveWriteFormat.Zip; SelectedVolumeSize = ArchiveVolumeSize.None; }
            if (!string.IsNullOrWhiteSpace(DestinationPath)) DestinationPath = Path.ChangeExtension(DestinationPath, value ? ".exe" : ".zip");
            OnPropertyChanged(); OnPropertyChanged(nameof(CanChooseArchiveFormat));
            OnPropertyChanged(nameof(CanChooseVolumeSize));
        }
    }
    public bool CanChooseArchiveFormat => !IsSelfExtracting && !HideFileNames;
    public bool CanMakeSelfExtracting => typeof(MainViewModel).Assembly.GetManifestResourceNames().Contains("FileBox.SfxTemplate");
    public string SelfExtractingLabel => Localization.Get("自解压 EXE（需 .NET 10 桌面运行时）");
    public string SelfExtractingHint => Localization.Get("仅单卷 ZIP。收件人需 .NET 10 桌面运行时（x64）。");
    private static async Task<ArchiveCreateResult> CreateSelfExtractingAsync(ArchiveCreateOptions options,
        IProgress<double> progress, CancellationToken token)
    {
        using var template = typeof(MainViewModel).Assembly.GetManifestResourceStream("FileBox.SfxTemplate")
            ?? throw new InvalidOperationException("此程序缺少自解压模板，请使用完整发布版。");
        return await SelfExtractingArchive.CreateAsync(options, template, progress, token);
    }
}
