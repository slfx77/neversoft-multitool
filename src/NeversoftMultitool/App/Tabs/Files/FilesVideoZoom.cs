// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Slfx77.Multitool.WinUI.Controls;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>
///     The Video view's zoom, moved for the Files video surface (<see cref="FilesVideoSurface" />): Zoom to fit, or
///     100% at the opened stream's natural size with scroll bars and a drag to pan, which leaves the player's transport
///     controls their own gestures. Changing it never recreates the playback.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesVideoZoom : IDisposable
{
    private readonly Func<(uint Width, uint Height)?> _naturalSize;
    private readonly ScrollViewerPanGesture _pan = new();
    private readonly Grid _panHost;
    private readonly NativeMediaPreview _player;
    private readonly ScrollViewer _scroller;
    private readonly ComboBox _zoom;
    private bool _disposed;

    /// <summary>Follows the zoom box and the pointer on the picture.</summary>
    /// <param name="zoom">The zoom box: Zoom to fit, then 100%.</param>
    /// <param name="scroller">The scroll viewer around the picture.</param>
    /// <param name="panHost">The element under the player that takes the pointer for panning.</param>
    /// <param name="player">The player.</param>
    /// <param name="naturalSize">The opened stream's natural size, or null while none is open.</param>
    internal FilesVideoZoom(ComboBox zoom, ScrollViewer scroller, Grid panHost, NativeMediaPreview player,
        Func<(uint Width, uint Height)?> naturalSize)
    {
        _zoom = zoom;
        _scroller = scroller;
        _panHost = panHost;
        _player = player;
        _naturalSize = naturalSize;
        zoom.SelectionChanged += OnZoomChanged;
        panHost.PointerPressed += OnPanPressed;
        panHost.PointerMoved += OnPanMoved;
        panHost.PointerReleased += OnPanEnded;
        panHost.PointerCanceled += OnPanEnded;
        panHost.PointerCaptureLost += OnPanEnded;
    }

    /// <summary>Whether the picture is shown one decoded pixel per screen pixel.</summary>
    private bool IsActualSize => _zoom.SelectedIndex == 1;

    /// <summary>Sizes the player to fit, or to the open stream's natural size at 100% with scrolling.</summary>
    internal void Apply()
    {
        if (_disposed)
        {
            return;
        }

        if (IsActualSize && _naturalSize() is { } size)
        {
            // 1:1 pixels: the player takes the stream's size, with scroll bars when it is larger.
            _player.Stretch = Stretch.None;
            _player.Width = size.Width;
            _player.ClearValue(FrameworkElement.HeightProperty);
            _player.VideoContentHeight = size.Height;
            _scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroller.HorizontalScrollMode = ScrollMode.Enabled;
            _scroller.VerticalScrollMode = ScrollMode.Enabled;
        }
        else
        {
            _player.Stretch = Stretch.Uniform;
            _player.ClearValue(FrameworkElement.WidthProperty);
            _player.ClearValue(FrameworkElement.HeightProperty);
            _player.VideoContentHeight = double.NaN;
            _scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroller.HorizontalScrollMode = ScrollMode.Disabled;
            _scroller.VerticalScrollMode = ScrollMode.Disabled;
            _scroller.ChangeView(0, 0, null, true);
        }
    }

    /// <summary>Ends a pan in progress, as a cleared preview does.</summary>
    internal void EndPan() => _pan.End();

    /// <summary>Stops following the controls and retires the pan.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _zoom.SelectionChanged -= OnZoomChanged;
        _panHost.PointerPressed -= OnPanPressed;
        _panHost.PointerMoved -= OnPanMoved;
        _panHost.PointerReleased -= OnPanEnded;
        _panHost.PointerCanceled -= OnPanEnded;
        _panHost.PointerCaptureLost -= OnPanEnded;
        _pan.Dispose();
    }

    /// <summary>Whether an element lies in the player's transport controls, whose gestures are their own.</summary>
    /// <param name="element">The pressed element.</param>
    /// <returns>True inside the transport controls.</returns>
    private static bool IsTransportPointer(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is MediaTransportControls)
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    /// <summary>Applies the chosen zoom without recreating the playback.</summary>
    /// <param name="sender">The zoom box.</param>
    /// <param name="args">Unused.</param>
    private void OnZoomChanged(object sender, SelectionChangedEventArgs args) => Apply();

    /// <summary>Starts a pan at 100%, unless the press is on the player's transport controls.</summary>
    /// <param name="sender">The pan host.</param>
    /// <param name="args">The press.</param>
    private void OnPanPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!_disposed && IsActualSize && !IsTransportPointer(args.OriginalSource as DependencyObject))
        {
            _pan.Begin(_panHost, _scroller, args);
        }
    }

    /// <summary>Moves the view while a pan is captured.</summary>
    /// <param name="sender">The pan host.</param>
    /// <param name="args">The pointer position.</param>
    private void OnPanMoved(object sender, PointerRoutedEventArgs args) => _pan.Move(args);

    /// <summary>Ends a pan on release, cancellation or capture loss.</summary>
    /// <param name="sender">The pan host.</param>
    /// <param name="args">Unused.</param>
    private void OnPanEnded(object sender, PointerRoutedEventArgs args) => _pan.End();
}
