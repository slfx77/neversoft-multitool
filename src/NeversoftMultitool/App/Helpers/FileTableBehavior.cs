using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using SharedFileTableBehavior = Slfx77.Multitool.WinUI.Tables.FileTableBehavior;

namespace NeversoftMultitool;

/// <summary>Preserves existing NMT XAML declarations while forwarding all native table behavior to Shared.</summary>
public sealed class FileTableBehavior : DependencyObject
{
    /// <summary>Supplies the application caption catalog before forwarding table activation.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(FileTableBehavior), new PropertyMetadata(false, IsEnabledChanged));
    /// <summary>The shared row marker, retained under the existing XAML helper name.</summary>
    public static readonly DependencyProperty IsRowProperty = SharedFileTableBehavior.IsRowProperty;
    /// <summary>The shared invariant header path, retained under the existing XAML helper name.</summary>
    public static readonly DependencyProperty SortPropertyProperty = SharedFileTableBehavior.SortPropertyProperty;

    /// <summary>Creates a compatibility declaration; the shared owner manages mounted interactions.</summary>
    public FileTableBehavior() { }

    /// <summary>Reads the existing application enable flag.</summary>
    /// <param name="element">The table host.</param><returns>The attached enable state.</returns>
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    /// <summary>Changes the existing enable flag and forwards activation through its callback.</summary>
    /// <param name="element">The table host.</param><param name="value">Whether table interactions are enabled.</param>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    /// <summary>Reads the shared schema-row marker.</summary>
    /// <param name="element">The row Grid.</param><returns>Its attached marker.</returns>
    public static bool GetIsRow(DependencyObject element) => SharedFileTableBehavior.GetIsRow(element);
    /// <summary>Forwards a schema-row marker without storing another state.</summary>
    /// <param name="element">The row Grid.</param><param name="value">Whether the Grid supplies row cells.</param>
    public static void SetIsRow(DependencyObject element, bool value) => SharedFileTableBehavior.SetIsRow(element, value);
    /// <summary>Reads the shared invariant sorting path.</summary>
    /// <param name="element">The header button.</param><returns>The existing row-property path.</returns>
    public static string GetSortProperty(DependencyObject element) => SharedFileTableBehavior.GetSortProperty(element);
    /// <summary>Forwards an existing header's invariant sorting path.</summary>
    /// <param name="element">The header button.</param><param name="value">The authored row-property path.</param>
    public static void SetSortProperty(DependencyObject element, string value) => SharedFileTableBehavior.SetSortProperty(element, value);
    /// <summary>Forwards visibility-only filtering while retaining original source/export scope.</summary>
    /// <param name="host">The table host.</param><param name="filter">The parent predicate, or null to clear it.</param>
    public static void SetRowFilter(Grid host, Predicate<object?>? filter) => SharedFileTableBehavior.SetRowFilter(host, filter);

    /// <summary>Provides NMT's English caption vocabulary and forwards the committed enable state.</summary>
    /// <param name="sender">The existing table host.</param><param name="args">The attached-property change.</param>
    private static void IsEnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not Grid) return;
        if (args.NewValue is true)
            SharedFileTableBehavior.SetEnglishCatalog(sender, ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US")));
        SharedFileTableBehavior.SetIsEnabled(sender, args.NewValue is true);
    }
}
