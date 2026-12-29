using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UnZipTool.App.Controls;

namespace UnZipTool.App;

public partial class MainWindow
{
    private static readonly (string Key, string Label)[] WorkspaceTools =
    [
        ("workflow", "自动化工作流"), ("scheduler", "任务调度"), ("autoExtract", "智能解压")
    ];

    private readonly List<Button> _minimalFeatureButtons = [];
    private readonly List<Button> _pageFeatureButtons = [];

    private void WorkspaceTools_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = WorkspaceToolsButton,
            Placement = PlacementMode.Bottom
        };
        foreach (var (key, label) in WorkspaceTools)
        {
            var item = new MenuItem { Header = Localization.Get(label) };
            item.Click += (_, _) => ActivateFeatureNavigation(key);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private Button CreateFeatureNavigationButton(string key, string label)
    {
        var icon = new TechIcon
        {
            Kind = key switch { "scheduler" => "schedule", "autoExtract" => "smart", _ => "workflow" },
            BoxDot = true,
            Navigation = true,
            Width = 25, Height = 25,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var text = new TextBlock
        {
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        text.SetResourceReference(TextBlock.TextProperty, label);
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(icon);
        content.Children.Add(text);
        var button = new Button
        {
            Tag = key, Name = "FeatureNav_" + key,
            MinWidth = 0, Height = 56, MinHeight = 56,
            Margin = new Thickness(0, 2, 0, 2),
            Padding = new Thickness(0), Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        button.SetResourceReference(AutomationProperties.NameProperty, label);
        button.SetResourceReference(ToolTipProperty, label);
        button.SetResourceReference(StyleProperty, "BoxDotTextButton");
        button.SetResourceReference(TemplateProperty, "BoxDotRailTemplate");
        button.Click += (_, _) => ActivateFeatureNavigation(key);
        button.MouseEnter += (_, _) => icon.AnimateBoxDotProbe(true);
        button.MouseLeave += (_, _) => icon.AnimateBoxDotProbe(icon.Selected);
        return button;
    }

    internal void ActivateFeatureNavigation(string key)
    {
        switch (key)
        {
            case "workflow": ShowWorkflowPage(); break;
            case "scheduler": ShowSchedulerPage(); break;
            case "autoExtract": ShowAutoExtractPage(); break;
            default: throw new ArgumentOutOfRangeException(nameof(key));
        }
    }

    private void SyncFeatureNavigation()
    {
        if (_minimalFeatureButtons.Count == 0)
        {
            foreach (var (key, label) in WorkspaceTools)
            {
                var button = CreateFeatureNavigationButton(key, label);
                button.Margin = new Thickness(5, 2, 5, 2);
                _minimalFeatureButtons.Add(button);
                EditorialRailModes.Children.Add(button);
            }
        }

        // At lower screen heights the tools menu leaves room for every primary action.
        var expanded = VisualTheme == AppVisualTheme.Minimal && ActualHeight >= 720;
        WorkspaceToolsButton.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        var selected = AutoExtractPageActive ? "autoExtract" : ActiveApplicationPage;
        foreach (var button in _minimalFeatureButtons.Concat(_pageFeatureButtons))
        {
            var side = _minimalFeatureButtons.Contains(button);
            button.Visibility = side && !expanded ? Visibility.Collapsed : Visibility.Visible;
            var active = Equals(button.Tag, selected);
            var ink = ResourceBrush(active ? "AccentTextBrush" :
                side ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
            button.Foreground = ink;
            if (button.Content is StackPanel panel && panel.Children[0] is TechIcon icon)
            {
                icon.Selected = active;
                icon.Foreground = ink;
                icon.AnimateBoxDotProbe(active || button.IsMouseOver);
                // English tool names can run wider than the compact navigation column.
                if (panel.Children[1] is TextBlock label && side)
                    label.Text = RailLabel((string)button.Tag);
            }
        }
        static string RailLabel(string key) => key switch
        {
            "workflow" => Localization.IsChinese ? Localization.Get("自动化工作流") : "Workflows",
            "scheduler" => Localization.IsChinese ? Localization.Get("任务调度") : "Scheduler",
            _ => Localization.IsChinese ? Localization.Get("智能解压") : "Auto extract"
        };
    }
}
