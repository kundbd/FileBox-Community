using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;

namespace UnZipTool.App;

public partial class MainWindow
{
    public static readonly DependencyProperty IsCompactWindowProperty = DependencyProperty.Register(nameof(IsCompactWindow), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool IsCompactWindow => (bool)GetValue(IsCompactWindowProperty);
    public static readonly DependencyProperty IsWideWorkspaceProperty = DependencyProperty.Register(nameof(IsWideWorkspace), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool IsWideWorkspace => (bool)GetValue(IsWideWorkspaceProperty);
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        var previousCompact=IsCompactWindow;
        var previousWide=IsWideWorkspace;
        SetValue(IsCompactWindowProperty, info.NewSize.Height < 760);
        SetValue(IsWideWorkspaceProperty, info.NewSize.Width >= 1100 && info.NewSize.Height >= 760);
        if (IsLoaded && (previousCompact!=IsCompactWindow || previousWide!=IsWideWorkspace)) RefreshVisualLayout();
    }
    private void ArchiveToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        // Studio layouts can leave less than half the window for the archive browser.
        var compact = e.NewSize.Width < 495;
        ArchiveSearchBox.Width = Math.Clamp(e.NewSize.Width * 0.40, 120, 190);
        Grid.SetColumnSpan(ArchiveDirectories, compact ? 2 : 1);
        ArchiveDirectories.Margin = new Thickness(0, 0, compact ? 0 : 10, 0);
        Grid.SetRow(ArchiveEditActions, compact ? 1 : 0);
        Grid.SetColumn(ArchiveEditActions, compact ? 0 : 2);
        Grid.SetColumnSpan(ArchiveEditActions, compact ? 3 : 1);
        ArchiveEditActions.Margin = new Thickness(0, compact ? 5 : 0, 0, 0);
    }

    private void EditZipMenu_Click(object sender, RoutedEventArgs args)
    {
        var menu = new ContextMenu();
        void Add(string text, RoutedEventHandler handler) { var item = new MenuItem { Header = Localization.Get(text) }; item.Click += handler; menu.Items.Add(item); }
        Add("添加文件…", async (_, _) =>
        {
            var picker = new OpenFileDialog { Title = Localization.Get("添加到 ZIP（同名文件会提示冲突）"), Multiselect = true };
            if (picker.ShowDialog(this) == true) await RunEdit(new(AddFiles: picker.FileNames));
        });
        Add("删除选中的包内文件…", async (_, _) =>
        {
            var names = EntriesGrid.SelectedItems.OfType<ArchiveEntryInfo>().Select(e => e.FileName).ToArray();
            if (names.Length == 0) { _viewModel.StatusText = Localization.Get("请先选择要从包内删除的文件。"); return; }
            if (MessageBox.Show(this, Localization.Format("从 ZIP 中删除这 {0} 个文件？失败时保留原压缩包。", names.Length), Localization.Get("删除包内文件"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await RunEdit(new(Delete: names));
        });
        Add("重命名选中的一个文件…", async (_, _) =>
        {
            if (EntriesGrid.SelectedItems.Count != 1 || EntriesGrid.SelectedItem is not ArchiveEntryInfo entry)
            { _viewModel.StatusText = Localization.Get("请选择一个文件进行重命名。"); return; }
            var box = new TextBox { Text = entry.FileName, Margin = new Thickness(0,12,0,12), MinHeight = 32 };
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = Localization.Get("新的包内路径（可包含子目录）"), TextWrapping = TextWrapping.Wrap }); panel.Children.Add(box);
            var save = new Button { Content = Localization.Get("保存名称"), MinWidth = 110, Height = 36, HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true }; panel.Children.Add(save);
            var dialog = new Window { Owner = this, Title = Localization.Get("重命名包内文件"), Width = 520, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel, ResizeMode = ResizeMode.NoResize };
            save.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(box.Text)) dialog.DialogResult = true; };
            if (dialog.ShowDialog() == true) await RunEdit(new(Rename: new Dictionary<string,string> { [entry.FileName] = box.Text.Trim() }));
        });
        menu.PlacementTarget = sender as UIElement; menu.IsOpen = true;
        async Task RunEdit(ZipEditRequest request)
        {
            try { await _viewModel.EditZipAsync(request); }
            catch (Exception e) { _viewModel.StatusText = Localization.Get("编辑未完成：") + e.Message; }
        }
    }
    private async void RecoverZip_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = Localization.Get("选择保存恢复结果的父目录（结果另建新文件夹）") };
        if (picker.ShowDialog(this) != true) return;
        var name = Path.GetFileNameWithoutExtension(_viewModel.ArchiveFilePath) + "_" + Localization.Get("恢复结果") + "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        void Show(bool success, string message) => MessageBox.Show(this, message, Localization.Get("ZIP 恢复"), MessageBoxButton.OK,
            success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        _viewModel.ArchiveRecoveryCompleted += Show;
        try { await _viewModel.RecoverZipAsync(Path.Combine(picker.FolderName, name)); }
        finally { _viewModel.ArchiveRecoveryCompleted -= Show; }
    }
}
