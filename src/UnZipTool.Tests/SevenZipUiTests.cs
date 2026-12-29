using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class SevenZipUiTests
{
    [Fact]
    public void SwitchingFormatChangesExtensionAndCapabilities()
    {
        var vm = new MainViewModel();
        vm.DestinationPath = "C:\\data.tar.gz";
        vm.SelectedFormat = ArchiveWriteFormat.TarGz;
        vm.SelectedLevel = ArchiveCompressionLevel.Maximum;
        vm.SelectedVolumeSize = ArchiveVolumeSize.Mb10;
        vm.SelectedFormat = ArchiveWriteFormat.SevenZip;
        Assert.Equal("C:\\data.7z", vm.DestinationPath);
        Assert.Equal(ArchiveCompressionLevel.Normal, vm.SelectedLevel);
        Assert.Equal(ArchiveVolumeSize.None, vm.SelectedVolumeSize);
        Assert.False(vm.CanSetCompressionPassword);
        Assert.False(vm.CanChooseCompressionLevel);
        Assert.False(vm.CanChooseVolumeSize);
        Assert.False(vm.CanProtectFileNames);
        vm.SelectedFormat = ArchiveWriteFormat.Zip;
        Assert.Equal("C:\\data.zip", vm.DestinationPath);
        Assert.True(vm.CanSetCompressionPassword);
        Assert.True(vm.CanChooseVolumeSize);
    }
    [Fact]
    public void PasswordIsNotSilentlyDiscardedWhenSelectingSevenZip()
    {
        var vm = new MainViewModel();
        vm.SetCompressionPassword("secret");
        vm.SelectedFormat = ArchiveWriteFormat.SevenZip;
        Assert.Equal(ArchiveWriteFormat.Zip, vm.SelectedFormat);
        Assert.Equal("secret", vm.CompressionPassword);
        Assert.Contains("不支持密码", vm.StatusText);
    }
    [Fact]
    public void SevenZipKeepsFixedSettingsAndProtectNamesSwitchesToZip()
    {
        var vm = new MainViewModel();
        vm.SelectedFormat = ArchiveWriteFormat.SevenZip;
        vm.SelectedLevel = ArchiveCompressionLevel.Maximum;
        vm.SelectedVolumeSize = ArchiveVolumeSize.Mb10;
        Assert.Equal(ArchiveCompressionLevel.Normal, vm.SelectedLevel);
        Assert.Equal(ArchiveVolumeSize.None, vm.SelectedVolumeSize);
        vm.HideFileNames = true;
        Assert.Equal(ArchiveWriteFormat.Zip, vm.SelectedFormat);
    }
}
