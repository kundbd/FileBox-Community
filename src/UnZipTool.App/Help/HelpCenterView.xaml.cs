using System.Windows;
using System.Windows.Controls;

namespace UnZipTool.App.Help;

/// <summary>
/// 帮助中心视图：离线内容（<see cref="HelpCatalog"/>）+ 搜索 + 分类 + 设置与通知。
///
/// 提取自原 HelpCenterWindow，支持主窗口独立页面或弹窗复用。
/// </summary>
public partial class HelpCenterView : UserControl
{

    private Action? _requestBack;

    /// <summary>页面返回回调（在主窗口页模式下返回工作区）。</summary>
    internal Action? RequestBack
    {
        get => _requestBack;
        set
        {
            _requestBack = value;
            UpdateCloseButtonText();
        }
    }

    private bool _isPageMode;

    /// <summary>是否处于页模式（独立页面由侧栏切换，不显示关闭按钮）。</summary>
    public bool IsPageMode
    {
        get => _isPageMode;
        set
        {
            _isPageMode = value;
            UpdateCloseButtonText();
        }
    }

    /// <summary>创建视图（不做任何联网动作）。</summary>
    public HelpCenterView()
    {
        InitializeComponent();

        ApplyStaticText();
        InitializeCategories();
        RefreshArticles();
        UpdateCloseButtonText();

        Loaded += (_, _) => SearchBox?.Focus();
    }

    private void UpdateCloseButtonText()
    {
        if (CloseButtonText is null)
        {
            return;
        }

        CloseButton.Visibility = _isPageMode || _requestBack != null
            ? Visibility.Collapsed : Visibility.Visible;
        CloseButtonText.Text = Localization.Get("关闭");
    }

    private void ApplyStaticText()
    {
        HeaderText.Text = Localization.Get("帮助中心");
        HeaderSubText.Text = Localization.Get("完全离线，不需要联网");
        HintText.Text = Localization.Get("帮助内容保存在本机。");
        HelpTabText.Text = Localization.Get("使用帮助");
        SettingsTabText.Text = Localization.Get("设置与通知");
        FooterHintText.Text = Localization.Get("提醒只在程序运行时有效。");
    }

    // ───────────────────────── 分类与搜索 ─────────────────────────

    private void InitializeCategories()
    {
        CategoryList.Items.Clear();
        CategoryList.Items.Add(BuildCategoryItem(HelpCatalog.AllCategoryId));

        foreach (var category in HelpCatalog.Categories)
        {
            CategoryList.Items.Add(BuildCategoryItem(category.Id));
        }

        // 默认停在「全部」：用户第一眼应该看到覆盖面，而不是某个子分类。
        CategoryList.SelectedIndex = 0;
    }

    private static ListBoxItem BuildCategoryItem(string categoryId) => new()
    {
        Content = Localization.Get(HelpCatalog.CategoryTitle(categoryId)),
        Tag = categoryId,
        Padding = new Thickness(8, 6, 8, 6),
    };

    private string SelectedCategoryId
        => (CategoryList?.SelectedItem as ListBoxItem)?.Tag as string ?? HelpCatalog.AllCategoryId;

    private void Category_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshArticles();

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => RefreshArticles();

    private void RefreshArticles()
    {
        if (ArticleList is null)
        {
            return;
        }

        var views = HelpCatalog
            .Search(SearchBox?.Text, SelectedCategoryId)
            .Select(static article => new HelpArticleView(article))
            .ToList();

        ArticleList.ItemsSource = views;

        if (EmptyHint is not null)
        {
            EmptyHint.Visibility = views.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (SearchPlaceholder is not null)
        {
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox?.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    // ───────────────────────── 标签切换 ─────────────────────────

    private void HelpTab_Checked(object sender, RoutedEventArgs e) => ShowPane(help: true);

    private void SettingsTab_Checked(object sender, RoutedEventArgs e) => ShowPane(help: false);

    private void ShowPane(bool help)
    {
        if (HelpPane is null || SettingsPane is null)
        {
            return;
        }

        HelpPane.Visibility = help ? Visibility.Visible : Visibility.Collapsed;
        SettingsPane.Visibility = help ? Visibility.Collapsed : Visibility.Visible;

        if (!help)
        {
            // 设置可能在别处（关于 → 设置）被改过，切回来时重新读一次。
            BackgroundSettings?.Reload();
        }
    }

    // ───────────────────────── 操作 ─────────────────────────

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_requestBack is not null)
        {
            _requestBack.Invoke();
            return;
        }

        Window.GetWindow(this)?.Close();
    }
}
