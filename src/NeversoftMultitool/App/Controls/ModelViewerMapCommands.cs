using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The WebView viewer's camera commands for the Levels page's one row, in the native view's order: the navigation
///     list, the View menu, then Frame.
/// </summary>
/// <remarks>
///     The View menu holds the projections, then the directions, then the two quarter turns the viewer's own toolbar
///     shows as arrows. The commands drive the viewer through its own calls and follow the mode the page reports, so
///     the F and O keys inside the picture move the list too. The projections apply in orbit mode only and stay in
///     place, unavailable, in Fly and Walk, as in the viewer's toolbar. The Models page keeps that toolbar.
/// </remarks>
internal sealed class ModelViewerMapCommands
{
    private static readonly string[] Modes = ["orbit", "fly", "walk"];
    private static readonly string[] ModeKeys = ["UI.Orbit", "UI.Fly", "UI.Walk"];
    private static readonly (ViewerProjection Projection, string Key)[] Projections =
    [
        (ViewerProjection.Perspective, "UI.Perspective"), (ViewerProjection.Orthographic, "UI.OrthographicTop"),
        (ViewerProjection.Isometric, "UI.Isometric"), (ViewerProjection.Trimetric, "UI.Trimetric")
    ];
    private static readonly string[] Directions = ["Front", "Back", "Left", "Right", "Top"];

    private readonly ComboBox _mode = new() { MinWidth = 86, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly RadioMenuFlyoutItem[] _projections;
    private readonly ModelViewerControl _viewer;
    private bool _updating;

    /// <summary>Builds the commands for one viewer and starts following its mode.</summary>
    /// <param name="viewer">The Levels page's WebView viewer.</param>
    /// <param name="localization">The window's display language.</param>
    internal ModelViewerMapCommands(ModelViewerControl viewer, LocalizationController localization)
    {
        _viewer = viewer;
        for (var index = 0; index < Modes.Length; index++)
        {
            var item = new ComboBoxItem { Tag = Modes[index] };
            localization.Bind(item, ContentControl.ContentProperty, ModeKeys[index]);
            AutomationProperties.SetAutomationId(item, "Levels.WebCamera.Mode." + ModeKeys[index][3..]);
            _mode.Items.Add(item);
        }
        localization.Bind(_mode, ToolTipService.ToolTipProperty,
            "UI.FTogglesFlyWalkOTogglesOrbitSpaceJumpsInWalkPCopiesThisViewToTheClipboar");
        Localization.SetContext(_mode, localization);
        Localization.BindShared(_mode, AutomationProperties.NameProperty, "SceneCamera.Mode");
        AutomationProperties.SetAutomationId(_mode, "Levels.WebCamera.Mode");

        var menu = new MenuFlyout();
        _projections = new RadioMenuFlyoutItem[Projections.Length];
        for (var index = 0; index < Projections.Length; index++)
        {
            var (projection, key) = Projections[index];
            var item = new RadioMenuFlyoutItem { GroupName = "Levels.WebCamera.Projection", Tag = projection };
            localization.Bind(item, MenuFlyoutItem.TextProperty, key);
            AutomationProperties.SetAutomationId(item, "Levels.WebCamera.Projection." + projection);
            item.Click += OnProjection;
            _projections[index] = item;
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var direction in Directions)
        {
            var item = new MenuFlyoutItem { Tag = direction };
            localization.Bind(item, MenuFlyoutItem.TextProperty, "UI." + direction);
            AutomationProperties.SetAutomationId(item, "Levels.WebCamera.View." + direction);
            item.Click += OnDirection;
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (step, key) in new[] { (-1, "UI.Rotate90Left"), (1, "UI.Rotate90Right") })
        {
            var item = new MenuFlyoutItem { Tag = step };
            localization.Bind(item, MenuFlyoutItem.TextProperty, key);
            AutomationProperties.SetAutomationId(item, "Levels.WebCamera.Turn." + (step < 0 ? "Left" : "Right"));
            item.Click += OnTurn;
            menu.Items.Add(item);
        }

        var views = new DropDownButton { MinWidth = 0, Flyout = menu };
        localization.Bind(views, ContentControl.ContentProperty, "UI.View");
        AutomationProperties.SetAutomationId(views, "Levels.WebCamera.Views");
        var frame = new Button { MinWidth = 0 };
        Localization.SetContext(frame, localization);
        Localization.BindShared(frame, ContentControl.ContentProperty, "SceneCamera.Frame");
        AutomationProperties.SetAutomationId(frame, "Levels.WebCamera.Frame");
        frame.Click += OnFrame;

        View = new ResponsiveCommandPanel { Children = { _mode, views, frame } };
        ShowViewerState();
        _mode.SelectionChanged += OnModeChosen;
        _viewer.ControlModeChanged += OnViewerModeChanged;
    }

    /// <summary>The commands, to place once in the row.</summary>
    internal FrameworkElement View { get; }

    /// <summary>Stops following the viewer, when the page closes.</summary>
    internal void Detach()
    {
        _viewer.ControlModeChanged -= OnViewerModeChanged;
    }

    /// <summary>Shows the viewer's mode in the list and its projection in the View menu.</summary>
    private void ShowViewerState()
    {
        _updating = true;
        try
        {
            _mode.SelectedIndex = Array.IndexOf(Modes, _viewer.ControlMode);
        }
        finally
        {
            _updating = false;
        }

        var orbit = _viewer.ControlMode == "orbit";
        var projection = _viewer.OrbitProjection;
        foreach (var item in _projections)
        {
            item.IsEnabled = orbit;
            item.IsChecked = item.Tag is ViewerProjection tag && tag == projection;
        }
    }

    /// <summary>Follows a mode the page or the viewer changed.</summary>
    /// <param name="sender">The viewer.</param>
    /// <param name="args">Empty.</param>
    private void OnViewerModeChanged(object? sender, EventArgs args)
    {
        ShowViewerState();
    }

    /// <summary>Switches the viewer to the mode chosen in the list.</summary>
    /// <param name="sender">The list.</param>
    /// <param name="args">The selection change.</param>
    private async void OnModeChosen(object sender, SelectionChangedEventArgs args)
    {
        if (_updating || _mode.SelectedItem is not ComboBoxItem { Tag: string mode })
        {
            return;
        }

        await _viewer.ChooseControlModeAsync(mode);
    }

    /// <summary>Chooses the projection of the clicked item.</summary>
    /// <param name="sender">The item.</param>
    /// <param name="args">The click.</param>
    private void OnProjection(object sender, RoutedEventArgs args)
    {
        if (sender is RadioMenuFlyoutItem { Tag: ViewerProjection projection })
        {
            _viewer.ChooseProjection(projection);
        }
    }

    /// <summary>Looks at the model from the clicked direction, back in orbit mode.</summary>
    /// <param name="sender">The item.</param>
    /// <param name="args">The click.</param>
    private async void OnDirection(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: string name })
        {
            var (azimuth, elevation) = ViewerCameraPresets.NamedView(name);
            await _viewer.SetViewAsync(azimuth, elevation);
        }
    }

    /// <summary>Turns the view a quarter round to the left or right.</summary>
    /// <param name="sender">The item.</param>
    /// <param name="args">The click.</param>
    private async void OnTurn(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: int step })
        {
            await _viewer.StepAzimuthAsync(step);
        }
    }

    /// <summary>Shows the whole model again.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="args">The click.</param>
    private async void OnFrame(object sender, RoutedEventArgs args)
    {
        await _viewer.FrameAsync();
    }
}
