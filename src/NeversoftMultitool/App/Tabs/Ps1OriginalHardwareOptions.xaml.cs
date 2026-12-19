// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>Retains the original hardware choices of one live PlayStation packet viewer.</summary>
public sealed partial class Ps1OriginalHardwareOptions : UserControl
{
    private NativeSceneView? _view;

    /// <summary>Creates both options with their default unchecked state.</summary>
    public Ps1OriginalHardwareOptions() => InitializeComponent();

    internal ScenePs1GpuViewerSettings Settings { get; } = new();

    internal void SetView(NativeSceneView? view)
    {
        _view = view;
        Visibility = view is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnEffectChanged(object sender, RoutedEventArgs args)
    {
        Settings.SetOriginalHardware(WarpedTextures.IsChecked == true, ReducedColors.IsChecked == true);
        if (_view is { Snapshot: { IsSourceCurrent: true, State: NativeSceneViewState.Prepared or NativeSceneViewState.Presented } } view)
        {
            view.RequestRedraw();
        }
    }
}
