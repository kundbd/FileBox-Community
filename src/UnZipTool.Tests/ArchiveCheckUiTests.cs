using System.IO;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.IO;

namespace UnZipTool.Tests;

public sealed class ArchiveCheckUiTests
{
    [Fact] public void CheckCommandTracksLoadedFileAndBusyState()
    {
        var model = new MainViewModel();
        Assert.False(model.CheckArchiveCommand.CanExecute(null));
        model.ArchiveFilePath = "test.zip";
        Assert.True(model.CheckArchiveCommand.CanExecute(null));
        model.IsBusy = true; Assert.False(model.CheckArchiveCommand.CanExecute(null));
        model.IsBusy = false; Assert.True(model.CheckArchiveCommand.CanExecute(null));
        model.ArchiveFilePath = null; Assert.False(model.CheckArchiveCommand.CanExecute(null));
    }
    [Fact] public void SfxSelectionForcesZipAndSingleOutput()
    {
        var model = new MainViewModel { DestinationPath = "test.zip", SelectedVolumeSize = UnZipTool.Core.Models.ArchiveVolumeSize.Mb10 };
        model.IsSelfExtracting = true;
        Assert.Equal("test.exe", model.DestinationPath);
        Assert.False(model.CanChooseArchiveFormat);
        Assert.Equal(UnZipTool.Core.Models.ArchiveVolumeSize.None, model.SelectedVolumeSize);
        model.IsSelfExtracting = false; Assert.Equal("test.zip", model.DestinationPath);
    }
    [Fact] public void AllPartsResolveToFirstVolumeForQueueDeduplication()
    {
        var one = ArchiveInput.GetFirstVolumePath(Path.Combine(Path.GetTempPath(), "test.zip.001"));
        var three = ArchiveInput.GetFirstVolumePath(Path.Combine(Path.GetTempPath(), "test.zip.003"));
        Assert.Equal(one, three);
    }
}
