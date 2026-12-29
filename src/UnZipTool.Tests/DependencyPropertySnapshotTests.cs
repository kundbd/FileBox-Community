using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using UnZipTool.App;

namespace UnZipTool.Tests;

public class DependencyPropertySnapshotTests
{
    [Fact]
    public void RestoresBindingsAndUnsetValuesAfterTemporaryLayout()
    {
        RunSta(() =>
        {
            var source = new TextBlock { Text = "original" };
            var target = new TextBlock();
            target.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = source });
            var snapshot = new DependencyPropertySnapshot(target, TextBlock.TextProperty, FrameworkElement.WidthProperty);
            snapshot.Set(TextBlock.TextProperty, "temporary").Set(FrameworkElement.WidthProperty, 50d);
            snapshot.Restore();
            Assert.True(BindingOperations.IsDataBound(target, TextBlock.TextProperty));
            source.Text = "updated";
            Assert.Equal("updated", target.Text);
            Assert.Same(DependencyProperty.UnsetValue, target.ReadLocalValue(FrameworkElement.WidthProperty));
        });
    }

    [Fact]
    public void DynamicResourceRemainsLiveAfterRestore()
    {
        RunSta(() =>
        {
            var target = new TextBlock();
            target.Resources["label"] = "original";
            target.SetResourceReference(TextBlock.TextProperty, "label");
            var snapshot = new DependencyPropertySnapshot(target, TextBlock.TextProperty);
            snapshot.Set(TextBlock.TextProperty, "temporary");
            snapshot.Restore();
            target.Resources["label"] = "updated";
            Assert.Equal("updated", target.Text);
        });
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
