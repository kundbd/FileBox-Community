using UnZipTool.Core.Models;

namespace UnZipTool.App.ViewModels;

public partial class MainViewModel
{
    private bool _hideFileNames;
    public bool HideFileNames
    {
        get => _hideFileNames;
        set
        {
            if (IsBusy || _hideFileNames == value) return;
            _hideFileNames = value;
            if (value)
            {
                IsSelfExtracting = false; SelectedFormat = ArchiveWriteFormat.Zip; SelectedVolumeSize = ArchiveVolumeSize.None;
                StatusText = "文件名保护：请设置密码。其他 AES ZIP 工具需要解开两层，文件盒子可直接打开。";
            }
            OnPropertyChanged(); OnPropertyChanged(nameof(CanChooseArchiveFormat));
            OnPropertyChanged(nameof(CanChooseVolumeSize));
        }
    }
}
