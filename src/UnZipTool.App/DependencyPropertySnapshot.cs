using System.Windows;
using System.Windows.Data;

namespace UnZipTool.App;

/// <summary>Restores local values and bindings after a temporary layout change.</summary>
internal sealed class DependencyPropertySnapshot
{
    private readonly DependencyObject _target;
    private readonly Entry[] _entries;

    internal DependencyPropertySnapshot(DependencyObject target, params DependencyProperty[] properties)
    {
        _target = target;
        _entries = properties.Distinct().Select(property => new Entry(
            property, target.ReadLocalValue(property), BindingOperations.GetBindingBase(target, property))).ToArray();
    }

    internal DependencyPropertySnapshot Set(DependencyProperty property, object? value)
    {
        if (!_entries.Any(entry => entry.Property == property))
            throw new ArgumentException("The property must be captured before it is changed.", nameof(property));
        _target.SetValue(property, value);
        return this;
    }

    internal void Restore()
    {
        foreach (var entry in _entries)
        {
            if (entry.Binding is not null)
                BindingOperations.SetBinding(_target, entry.Property, entry.Binding);
            else if (ReferenceEquals(entry.Value, DependencyProperty.UnsetValue))
                _target.ClearValue(entry.Property);
            else
                _target.SetValue(entry.Property, entry.Value);
        }
    }

    private sealed record Entry(DependencyProperty Property, object Value, BindingBase? Binding);
}
