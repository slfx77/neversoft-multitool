using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool;

/// <summary>Retains authored app resource declarations while forwarding binding behavior to the shared window controller.</summary>
public static class LiveText
{
    /// <summary>The active window's display language; no process formatting culture is changed.</summary>
    public static DisplayLanguage Strings => MainWindow.Instance!.DisplayLanguage;
    /// <summary>Explicit property/resource declarations used by existing XAML.</summary>
    public static readonly DependencyProperty KeysProperty = DependencyProperty.RegisterAttached(
        "Keys", typeof(string), typeof(LiveText), new PropertyMetadata("", OnKeysChanged));
    /// <summary>Reads authored resource mappings.</summary>
    /// <param name="target">The XAML object.</param><returns>Its explicit mappings.</returns>
    public static string GetKeys(DependencyObject target) => (string)target.GetValue(KeysProperty);
    /// <summary>Attaches authored resource mappings.</summary>
    /// <param name="target">The XAML object.</param><param name="value">Property/resource declarations.</param>
    public static void SetKeys(DependencyObject target, string value) => target.SetValue(KeysProperty, value);
    /// <summary>Forwards a retained display message to the common controller.</summary>
    /// <param name="target">The target.</param><param name="property">The display property.</param><param name="key">The resource key.</param><param name="arguments">Captured display arguments.</param>
    public static void Bind(DependencyObject target, DependencyProperty property, string key, params object?[] arguments)
        => Owner(target).Bind(target, property, key, arguments);
    /// <summary>Forwards a display text built from several resources to the common controller.</summary>
    /// <param name="target">The target.</param><param name="property">The display property.</param>
    /// <param name="render">Builds the text from the current catalog, again on each language change.</param>
    public static void Bind(DependencyObject target, DependencyProperty property, Func<IStringCatalog, string> render)
        => Owner(target).Bind(target, property, render);
    /// <summary>Publishes untranslated data and retires a former display binding.</summary>
    /// <param name="target">The target.</param><param name="property">The property.</param><param name="value">The exact source value.</param>
    public static void SetValue(DependencyObject target, DependencyProperty property, object? value)
        => Owner(target).SetRaw(target, property, value);
    /// <summary>Parses declarations through the shared typed display-property vocabulary.</summary>
    /// <param name="target">The XAML object.</param><param name="args">The declaration change.</param>
    private static void OnKeysChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is string value)
        {
            var owner = Slfx77.Multitool.WinUI.Localization.Localization.GetContext(target)
                ?? MainWindow.Instance?.Localization;
            if (owner is not null)
            {
                owner.BindKeys(target, value);
            }
            else
            {
                Slfx77.Multitool.WinUI.Localization.Localization.BindKeys(target, value);
            }
        }
    }
    /// <summary>Resolves a caption independently of temporary sorting decorations.</summary>
    /// <param name="target">The target.</param><param name="property">The display property.</param><param name="fallback">The unregistered value.</param><returns>The localized caption.</returns>
    internal static string Resolve(DependencyObject target, DependencyProperty property, string fallback)
        => Owner(target).Resolve(target, property, fallback);
    /// <summary>Resolves the English caption only for existing invariant property-name matching.</summary>
    /// <param name="target">The target.</param><param name="property">The display property.</param><param name="fallback">The unregistered value.</param><returns>The English caption.</returns>
    internal static string ResolveEnglish(DependencyObject target, DependencyProperty property, string fallback)
        => Owner(target).Resolve(target, property, fallback,
            Core.Settings.ExploreStrings.Create(System.Globalization.CultureInfo.GetCultureInfo("en-US")));
    /// <summary>Uses the target's existing window owner, falling back only during initial XAML construction.</summary>
    /// <param name="target">The existing resource target.</param>
    /// <returns>The controller associated with this target's retained window.</returns>
    private static Slfx77.Multitool.WinUI.Localization.LocalizationController Owner(DependencyObject target)
        => Slfx77.Multitool.WinUI.Localization.Localization.GetContext(target) ?? MainWindow.Instance!.Localization;

}
