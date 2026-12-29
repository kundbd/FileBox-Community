using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UnZipTool.App.ViewModels;
using UnZipTool.Core.Models;

namespace UnZipTool.App;

public partial class MainWindow
{
    private const double GalleryTileWidth = 110;
    private const double GalleryTileHeight = 120;

    /// <summary>类型图标尺寸：矢量绘制，随 DPI 缩放不糊。</summary>
    private const double GalleryIconWidth = 72;
    private const double GalleryIconHeight = 64;

    /// <summary>卡片网格实例；未进入参考场景（或场景已拆）时为 <see langword="null"/>。</summary>
    private ListBox? _referenceFileGallery;

    /// <summary>右键落在哪一张卡上：右键菜单的「预览」以它为准。</summary>
    private ArchiveEntryInfo? _galleryContextItem;

    /// <summary>选中同步的防重入旗标：卡片 ↔ 原表格只允许单向传播一层。</summary>
    private bool _gallerySelectionSync;

    private MenuItem? _galleryPreviewItem;
    private MenuItem? _galleryExtractItem;

    /// <summary>
    /// 卡片网格实例（未挂载时为 <see langword="null"/>）。
    /// </summary>
    internal ListBox? ReferenceFileGallery => _referenceFileGallery;

    // ───────────────────────────── 构建 ─────────────────────────────

    /// <summary>
    /// 在 <c>SingleArchivePanel</c> 的第 2 行挂上卡片网格，并把原表格收起来。
    ///
    /// **只能在参考场景的构建路径里调用**（<c>ApplyReferenceSceneLayout</c> /
    /// <c>PolishReferenceScene</c>）：那时场景画布已建好，卡片尺寸、玻璃底与浅色墨色都已就位。
    /// 在其它布局里调用会直接返回，不会把普通界面的表格藏掉。
    ///
    /// 重复调用安全：先经 <see cref="RemoveReferenceGallery"/> 卸掉上一份再建新的一份，
    /// 并重新登记撤销动作（<c>_referenceUndo</c> 每次重建前会被清空，不会重复登记）。
    /// </summary>
    private void BuildReferenceGallery()
    {
        // 只服务参考场景：画布存在 = 正处在场景构建中 / 已构建好
        if (SingleArchivePanel is null || (!ReferenceSceneActive && _referenceSceneCanvas is null))
        {
            return;
        }

        RemoveReferenceGallery();

        // WrapPanel creates every tile. Keep large archives on the virtualized table.
        if (_viewModel.Entries.Count > 200)
        {
            return;
        }

        var gallery = new ListBox
        {
            // 刻意不设 Name / 不 RegisterName：这是"可整体撤销的临时视图"，
            // 不参与 x:Name 字段与名字域查找，拆卸只认这里的字段引用。
            SelectionMode = SelectionMode.Extended,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 2, 4, 6),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Top,
            ItemTemplate = BuildGalleryTileTemplate(),
            ItemContainerStyle = BuildGalleryTileContainerStyle(),
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel))),
            ToolTip = Localization.Get("双击在软件内预览文本或常见静态图片，不会运行包内程序。"),
        };

        // 竖排滚动留在列表内部：卡片网格永远不会撑破 650×320 的内容卡
        ScrollViewer.SetHorizontalScrollBarVisibility(gallery, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(gallery, ScrollBarVisibility.Auto);

        gallery.SetBinding(
            ItemsControl.ItemsSourceProperty,
            new Binding(nameof(MainViewModel.EntriesView)) { Source = _viewModel });

        // 没有条目时整块收起，让原来的 ArchiveEmptyHint 接管（不另造空状态）
        gallery.SetBinding(
            UIElement.VisibilityProperty,
            new Binding(nameof(MainViewModel.HasEntries))
            {
                Source = _viewModel,
                Converter = new BooleanToVisibilityConverter(),
            });

        gallery.SelectionChanged += GallerySelectionChanged;
        gallery.MouseDoubleClick += GalleryMouseDoubleClick;
        gallery.PreviewMouseRightButtonDown += GalleryPreviewMouseRightButtonDown;
        gallery.ContextMenu = BuildGalleryContextMenu();

        Grid.SetRow(gallery, 2);
        SingleArchivePanel.Children.Add(gallery);
        _referenceFileGallery = gallery;

        // 原表格让位（DP 值走 Snapshot，切主题 / 改尺寸时自动还原）
        Remember(EntriesGrid, VisibilityProperty).Set(VisibilityProperty, Visibility.Collapsed);

        // 原表格 → 卡片的反向同步；原来的 SelectionChanged 处理函数保持不动
        EntriesGrid.SelectionChanged += GalleryGridSelectionChanged;

        // 卸载登记：解绑事件、摘控件、字段置空（_referenceUndo 按逆序执行）
        _referenceUndo.Add(RemoveReferenceGallery);
        SyncGridSelectionToGallery();
    }

    /// <summary>
    /// 摘掉卡片网格并把原表格的可见性交还给 Snapshot。幂等：没挂载时只做事件解绑。
    /// （<c>EntriesGrid.Visibility</c> 不在这里恢复 —— 它由 <see cref="Remember"/> 负责。）
    /// </summary>
    private void RemoveReferenceGallery()
    {
        var gallery = _referenceFileGallery;
        _referenceFileGallery = null;
        _galleryContextItem = null;
        _galleryPreviewItem = null;
        _galleryExtractItem = null;
        _gallerySelectionSync = false;

        EntriesGrid.SelectionChanged -= GalleryGridSelectionChanged;

        if (gallery is null)
        {
            return;
        }

        gallery.SelectionChanged -= GallerySelectionChanged;
        gallery.MouseDoubleClick -= GalleryMouseDoubleClick;
        gallery.PreviewMouseRightButtonDown -= GalleryPreviewMouseRightButtonDown;
        gallery.ContextMenu = null;
        BindingOperations.ClearBinding(gallery, ItemsControl.ItemsSourceProperty);
        BindingOperations.ClearBinding(gallery, UIElement.VisibilityProperty);

        if (gallery.Parent is Panel parent)
        {
            parent.Children.Remove(gallery);
        }
    }

    // ───────────────────────────── 卡片外观 ─────────────────────────────

    /// <summary>
    /// 单张卡片：圆角底 + 矢量类型图标 72×64 + 文件名（取最后一段）+ 大小（SizeText），
    /// ToolTip 是包内完整路径。用代码建 DataTemplate（而不是往 XAML 加资源）——
    /// 这一层要能随参考场景整层撤销，不在主窗口资源里留任何东西。
    ///
    /// 卡片底色与图标文字随明暗模式一起切换。
    /// </summary>
    private static DataTemplate BuildGalleryTileTemplate()
    {
        var tile = new FrameworkElementFactory(typeof(Border));
        tile.SetValue(FrameworkElement.WidthProperty, GalleryTileWidth);
        tile.SetValue(FrameworkElement.HeightProperty, GalleryTileHeight);
        tile.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 3, 4, 6));
        tile.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        tile.SetValue(Border.BackgroundProperty, AppTheme.CurrentIsDark ? Tint(0x21, 0x30, 0x52, 0x9D) : Tint(0xFF, 0xFF, 0xFF, 0x8C));
        tile.SetValue(Border.BorderBrushProperty, AppTheme.CurrentIsDark ? Tint(0x68, 0x88, 0xBD, 0x7F) : Tint(0xD8, 0xE4, 0xFA, 0xC0));
        tile.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        tile.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
        tile.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(ArchiveEntryInfo.FileName)));

        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
        stack.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        stack.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetValue(FrameworkElement.WidthProperty, GalleryIconWidth);
        icon.SetValue(FrameworkElement.HeightProperty, GalleryIconHeight);
        icon.SetValue(Image.StretchProperty, Stretch.Uniform);
        icon.SetValue(UIElement.IsHitTestVisibleProperty, false);
        icon.SetBinding(
            Image.SourceProperty,
            new Binding(nameof(ArchiveEntryInfo.FileName)) { Converter = GalleryFileIconConverter.Instance });
        stack.AppendChild(icon);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetValue(TextBlock.FontSizeProperty, 12d);
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        name.SetValue(FrameworkElement.MaxWidthProperty, GalleryTileWidth - 12);
        name.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        name.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 7, 0, 0));
        name.SetBinding(
            TextBlock.TextProperty,
            new Binding(nameof(ArchiveEntryInfo.FileName)) { Converter = GalleryLeafNameConverter.Instance });
        stack.AppendChild(name);

        var size = new FrameworkElementFactory(typeof(TextBlock));
        size.SetValue(TextBlock.FontSizeProperty, 11d);
        size.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        size.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        size.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        size.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 0));
        size.SetBinding(TextBlock.TextProperty, new Binding(nameof(ArchiveEntryInfo.SizeText)));
        stack.AppendChild(size);

        tile.AppendChild(stack);
        return new DataTemplate { VisualTree = tile };
    }

    /// <summary>
    /// 卡片的悬停 / 选中外框。模板内层 Border 用 <see cref="TemplateBindingExtension"/> 读容器
    /// 自己的 Background / BorderBrush，于是触发器只改 <see cref="ListBoxItem"/> 的属性，
    /// 不必给模板元素起名字（也就不涉及名字域）。
    /// </summary>
    private static Style BuildGalleryTileContainerStyle()
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(18));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        frame.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(content);

        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = frame };

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, AppTheme.CurrentIsDark ? Tint(0x49, 0x64, 0x94) : Tint(0xE8, 0xF1, 0xFF, 0xB8)));
        hover.Setters.Add(new Setter(Control.BorderBrushProperty, Tint(0xC7, 0xDB, 0xF7, 0xE0)));
        template.Triggers.Add(hover);

        // 排在悬停之后：两者同时命中时，选中态覆盖悬停态
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, AppTheme.CurrentIsDark ? Tint(0x3F, 0x62, 0xBA) : Tint(0xDC, 0xE9, 0xFF, 0xE6)));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty, Tint(0x3D, 0x8D, 0xFF)));
        template.Triggers.Add(selected);

        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        return style;
    }

    // ───────────────────────────── 右键菜单 ─────────────────────────────

    /// <summary>
    /// 卡片的右键菜单：预览 / 仅解压选中 / 清空当前压缩包。全是**既有动作**：
    /// 前两项委派原表格的处理函数，第三项直接挂 <c>ClearArchivesCommand</c>
    /// （可用性跟着 ViewModel 的忙碌状态自动刷新）。这里**不做任何删除磁盘文件的操作**。
    /// </summary>
    private ContextMenu BuildGalleryContextMenu()
    {
        var menu = new ContextMenu();

        _galleryPreviewItem = new MenuItem
        {
            Header = Localization.Get("预览"),
            ToolTip = Localization.Get("双击在软件内预览文本或常见静态图片，不会运行包内程序。"),
        };
        _galleryPreviewItem.Click += GalleryPreviewClick;

        _galleryExtractItem = new MenuItem
        {
            Header = Localization.Get("仅解压选中"),
            ToolTip = Localization.Get("只解压列表中选中的文件（Ctrl / Shift 可多选）"),
        };
        _galleryExtractItem.Click += GalleryExtractSelectedClick;

        // 清空的是**选择**（路径 / 队列 / 条目 / 搜索词），原压缩包留在磁盘原位置
        var clear = new MenuItem
        {
            Header = Localization.Get("清空当前压缩包"),
            Command = _viewModel.ClearArchivesCommand,
            ToolTip = Localization.Get("清空路径与列表选择；不会删除任何文件"),
        };

        menu.Items.Add(_galleryPreviewItem);
        menu.Items.Add(_galleryExtractItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(clear);

        // 菜单是独立 Popup：打开时再校一次可用性，不会显示过期的灰 / 亮状态
        menu.Opened += (_, _) => UpdateGalleryMenuState();
        return menu;
    }

    /// <summary>按当前选中数量刷新菜单可用性（清空项的可用性由命令自己管）。</summary>
    private void UpdateGalleryMenuState()
    {
        var hasSelection = _referenceFileGallery?.SelectedItems.Count > 0;

        if (_galleryPreviewItem is not null)
        {
            _galleryPreviewItem.IsEnabled = hasSelection;
        }

        if (_galleryExtractItem is not null)
        {
            _galleryExtractItem.IsEnabled = hasSelection;
        }
    }

    /// <summary>
    /// 右键落在哪张卡上。与资源管理器一致：右键未选中的卡片 → 只选它（于是菜单动作作用于它）；
    /// 右键已选中的卡片 → 保留整组多选（于是「仅解压选中」拿到的是整组）。
    /// </summary>
    private void GalleryPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox gallery)
        {
            return;
        }

        var container = ItemsControl.ContainerFromElement(gallery, e.OriginalSource as DependencyObject) as ListBoxItem;
        _galleryContextItem = container?.DataContext as ArchiveEntryInfo;

        if (container is not null && !container.IsSelected)
        {
            gallery.SelectedItem = container.DataContext;
        }

        UpdateGalleryMenuState();
    }

    /// <summary>「预览」：先同步选中，再走原表格的双击预览（不在这里重写预览）。</summary>
    private void GalleryPreviewClick(object sender, RoutedEventArgs e)
    {
        if (_referenceFileGallery is not { } gallery)
        {
            return;
        }

        SyncGallerySelectionToGrid();

        // 预览的是"右键点的那一张"：把原表格的主选中项对准它（原表格的处理函数读 SelectedItem）。
        // 同步旗标置位，避免这次"定位"被反向写回卡片、把多选改掉。
        if (_galleryContextItem is { } target && EntriesGrid.SelectedItems.Contains(target))
        {
            _gallerySelectionSync = true;
            try
            {
                EntriesGrid.SelectedItem = target;
            }
            finally
            {
                _gallerySelectionSync = false;
            }
        }

        // 既有处理函数在第一个 await 之前就把 SelectedItem 读走了，所以下面这行不会影响到预览
        EntriesGrid_MouseDoubleClick(gallery, new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left));

        // 上面那一步可能把原表格的选中收窄成一项；这里拉回与卡片一致，
        // 保证紧接着点「仅解压选中」读到的仍是用户在卡片上选的那些
        SyncGallerySelectionToGrid();
    }

    /// <summary>「仅解压选中」：先同步选中，再委派既有的 <c>ExtractSelected_Click</c>（它读原表格选中项）。</summary>
    private void GalleryExtractSelectedClick(object sender, RoutedEventArgs e)
    {
        SyncGallerySelectionToGrid();
        ExtractSelected_Click(sender, e);
    }

    // ───────────────────────────── 选中同步 ─────────────────────────────

    /// <summary>卡片选中变化 → 写回原表格（未被反向同步触发时）。</summary>
    private void GallerySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_gallerySelectionSync)
        {
            return;
        }

        SyncGallerySelectionToGrid();
    }

    /// <summary>原表格选中变化 → 写回卡片（未被同步写回触发时）。</summary>
    private void GalleryGridSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_gallerySelectionSync)
        {
            return;
        }

        SyncGridSelectionToGallery();
    }

    /// <summary>
    /// 卡片 → 原表格：「仅解压选中」/ 编辑 ZIP / 预览都读原表格的选中项，
    /// 所以原表格始终是那份"动作依据"。
    /// </summary>
    private void SyncGallerySelectionToGrid()
    {
        if (_referenceFileGallery is not { } gallery)
        {
            return;
        }

        _gallerySelectionSync = true;
        try
        {
            // 先快照再改：直接遍历 SelectedItems 时修改集合会抛异常
            var selected = gallery.SelectedItems.Cast<object>().ToArray();

            EntriesGrid.SelectedItems.Clear();
            foreach (var item in selected)
            {
                EntriesGrid.SelectedItems.Add(item);
            }
        }
        finally
        {
            _gallerySelectionSync = false;
        }

        // 原表格的 SelectionChanged 负责把数量写回 _viewModel.SelectionCount（既有行为，不重复实现）
        UpdateGalleryMenuState();
    }

    /// <summary>原表格 → 卡片：搜索过滤、程序化清空选择时卡片跟着更新。</summary>
    private void SyncGridSelectionToGallery()
    {
        if (_referenceFileGallery is not { } gallery)
        {
            return;
        }

        _gallerySelectionSync = true;
        try
        {
            var selected = EntriesGrid.SelectedItems.Cast<object>().ToArray();

            gallery.SelectedItems.Clear();
            foreach (var item in selected)
            {
                gallery.SelectedItems.Add(item);
            }
        }
        finally
        {
            _gallerySelectionSync = false;
        }

        UpdateGalleryMenuState();
    }

    /// <summary>双击卡片：先同步选中，再委派原表格的双击预览（解压 / 预览逻辑不在这里重写）。</summary>
    private void GalleryMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        SyncGallerySelectionToGrid();
        EntriesGrid_MouseDoubleClick(sender, e);
    }

    // ───────────────────────────── 视图辅助类型 ─────────────────────────────

    /// <summary>
    /// 包内路径 → 文件名最后一段（卡片上只显示名字，完整路径进 ToolTip）。
    /// 目录条目（以 / 或 \ 结尾）去尾分隔符后再取最后一段。
    /// </summary>
    private sealed class GalleryLeafNameConverter : IValueConverter
    {
        internal static readonly GalleryLeafNameConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path))
            {
                return "—";
            }

            var trimmed = path.TrimEnd('/', '\\');
            var index = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            var leaf = index >= 0 ? trimmed[(index + 1)..] : trimmed;

            return string.IsNullOrWhiteSpace(leaf) ? "—" : leaf;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// 包内路径 → 彩色矢量类型图标（<see cref="DrawingImage"/>，冻结后按"类别 + 字母"缓存）。
    ///
    /// 只按扩展名分类，**不读归档内容、不解码图片**：这一层在任何大小的包上都是常数开销。
    /// 冻结的意义是图形可跨元素共享且没有变更通知开销；万一冻结失败（组合里含不可冻结的
    /// 子对象）也不影响显示，只是少一点性能收益，所以不往外抛。
    /// </summary>
    private sealed class GalleryFileIconConverter : IValueConverter
    {
        internal static readonly GalleryFileIconConverter Instance = new();

        private static readonly Dictionary<string, ImageSource> IconCache = new(StringComparer.Ordinal);

        private static readonly Typeface LetterTypeface = new(
            new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => IconFor(value as string);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;

        private static ImageSource IconFor(string? fileName)
        {
            var (category, letter) = Classify(fileName);
            var key = category + "|" + letter;

            lock (IconCache)
            {
                if (IconCache.TryGetValue(key, out var cached))
                {
                    return cached;
                }

                var built = BuildIcon(category, letter);
                IconCache[key] = built;
                return built;
            }
        }

        /// <summary>类别 + 显示用的短扩展字母（最多 4 个字符）。</summary>
        private static (string Category, string Letter) Classify(string? fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return ("other", "FILE");
            }

            // 目录条目：压缩包里常常只有目录记录
            if (fileName.EndsWith('/') || fileName.EndsWith('\\'))
            {
                return ("folder", string.Empty);
            }

            var extension = Path.GetExtension(fileName);
            if (extension.Length <= 1)
            {
                return ("other", "FILE");
            }

            var letters = extension[1..].ToUpperInvariant();
            if (letters.Length > 4)
            {
                letters = letters[..4];
            }

            return (CategoryFor(extension[1..].ToLowerInvariant()), letters);
        }

        private static string CategoryFor(string extension) => extension switch
        {
            "pdf" => "pdf",
            "xls" or "xlsx" or "xlsm" or "xlsb" or "ods" or "csv" => "xls",
            "doc" or "docx" or "docm" or "dot" or "dotx" or "rtf" or "odt" or "wps" => "doc",
            "png" or "jpg" or "jpeg" or "jpe" or "gif" or "bmp" or "webp" or "ico" or "svg"
                or "tif" or "tiff" or "heic" or "avif" => "image",
            _ => "other",
        };

        private static Color ColorFor(string category) => category switch
        {
            "pdf" => Color.FromRgb(0xE5, 0x48, 0x4D),    // 红
            "xls" => Color.FromRgb(0x21, 0xA3, 0x66),    // 绿
            "doc" => Color.FromRgb(0x2B, 0x6C, 0xB0),    // 蓝
            "image" => Color.FromRgb(0x7C, 0x4D, 0xFF),  // 紫
            "folder" => Color.FromRgb(0x2F, 0x6F, 0xE0), // 蓝（比 DOC 亮一档，和文档不混）
            _ => Color.FromRgb(0x7A, 0x86, 0x99),        // 灰
        };

        /// <summary>在 72×64 的坐标系里画：浅色圆角背板 + 纸张 / 文件夹 + 短扩展字母。</summary>
        private static ImageSource BuildIcon(string category, string letter)
        {
            var color = ColorFor(category);
            var group = new DrawingGroup();

            // ① 浅色圆角背板：让图标在玻璃卡上有一块稳定的底色
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(Color.FromArgb(0x1A, color.R, color.G, color.B)),
                null,
                new RectangleGeometry(new Rect(6, 2, 60, 58), 14, 14)));

            if (category == "folder")
            {
                // 文件夹：后片（带耳）+ 亮一档的前片
                group.Children.Add(new GeometryDrawing(
                    new SolidColorBrush(color), null, Geometry.Parse("M12,16 H30 L37,24 H60 V56 H12 Z")));
                group.Children.Add(new GeometryDrawing(
                    new SolidColorBrush(Lighten(color, 0.38)), null, new RectangleGeometry(new Rect(12, 27, 48, 29), 5, 5)));
                return FreezeIcon(new DrawingImage(group));
            }

            // ② 纸张：主体 + 折角
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(color), null, Geometry.Parse("M22,7 H44 L58,21 V57 H22 Z")));
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(Lighten(color, 0.55)), null, Geometry.Parse("M44,7 L58,21 H44 Z")));

            // ③ 短扩展字母：白字，居中在纸张下半部
            if (letter.Length > 0)
            {
                var fontSize = letter.Length switch { <= 2 => 15d, 3 => 12d, _ => 10d };
                var text = new FormattedText(
                    letter, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    LetterTypeface, fontSize, Brushes.White, 1.0);

                var origin = new Point(40 - (text.Width / 2), 40 - (text.Height / 2));
                group.Children.Add(new GeometryDrawing(Brushes.White, null, text.BuildGeometry(origin)));
            }

            return FreezeIcon(new DrawingImage(group));
        }

        private static ImageSource FreezeIcon(DrawingImage image)
        {
            try
            {
                if (image.CanFreeze)
                {
                    image.Freeze();
                }
            }
            catch (InvalidOperationException)
            {
                // 冻结失败只是少一点共享收益，图标照常显示
            }

            return image;
        }

        /// <summary>朝白色插值（用于折角 / 文件夹前片这类同色系亮面）。</summary>
        private static Color Lighten(Color color, double amount) => Color.FromArgb(
            color.A,
            (byte)(color.R + ((255 - color.R) * amount)),
            (byte)(color.G + ((255 - color.G) * amount)),
            (byte)(color.B + ((255 - color.B) * amount)));
    }
}
