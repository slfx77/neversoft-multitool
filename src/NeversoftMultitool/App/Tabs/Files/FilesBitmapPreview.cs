// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     Shows a bitmap on the Files picture surface as the Bitmaps view shows it, with that view's two controls
///     beside the picture: Width and Auto ("Files.Preview.Bitmap.Width", "Files.Preview.Bitmap.AutoWidth"). A format
///     without a recorded width is decoded at its detected width until the person types one; the typed width stays
///     on the bitmap's row (<see cref="FilesBitmapRow.WidthOverride" />), where the tile and a later export read it.
///     A GIF offers its frames in the picture control.
/// </summary>
/// <remarks>
///     Use on the UI thread; decoding runs on workers under the lease the caller holds while the bitmap is shown.
///     A width or frame change decodes again by itself; <see cref="StopAsync" /> waits for those decodes, so the
///     caller releases its lease only afterwards.
/// </remarks>
internal sealed class FilesBitmapPreview : IDisposable
{
    private const int WidthDebounceMilliseconds = 300;

    private readonly CheckBox _auto;
    private readonly ImagePreviewControl _image;
    private readonly TextBlock _info;
    private readonly FrameworkElement _panel;
    private readonly FilesBitmapRows _rows;
    private readonly NumberBox _width;
    private bool _disposed;
    private FilesPngImage? _displayedPng;
    private int _displayedFrame;
    private string? _frameDiagnostic;
    private ImageFrameOption[] _frameOptions = [];
    private bool _hasFrames;
    private LocalizationController? _localization;
    private BrowseNode? _node;
    private Task _pending = Task.CompletedTask;
    private long _revision;
    private FilesBitmapRow? _row;
    private CancellationToken _shown;
    private bool _suppressWidthEvents;
    private CancellationTokenSource? _work;

    /// <summary>Connects the picture, the text below it and the width controls.</summary>
    /// <param name="image">The picture control, shared with the texture preview.</param>
    /// <param name="info">The text below the picture.</param>
    /// <param name="panel">The row holding the width controls, shown only for a bitmap that needs a width.</param>
    /// <param name="width">The Width box.</param>
    /// <param name="auto">The Auto check box.</param>
    /// <param name="rows">The bitmap rows shared with the tile pictures.</param>
    internal FilesBitmapPreview(ImagePreviewControl image, TextBlock info, FrameworkElement panel, NumberBox width,
        CheckBox auto, FilesBitmapRows rows)
    {
        _image = image;
        _info = info;
        _panel = panel;
        _width = width;
        _auto = auto;
        _rows = rows;
        width.Minimum = FilesBitmapRow.MinimumWidth;
        width.Maximum = FilesBitmapRow.MaximumWidth;
        image.FrameChanged += OnFrameChanged;
        width.ValueChanged += OnWidthValueChanged;
        auto.Checked += OnAutoChanged;
        auto.Unchecked += OnAutoChanged;
    }

    /// <summary>Raised after a picture was decoded at a width the person changed: the node whose tile is out of date.</summary>
    internal event EventHandler<BrowseNode>? WidthChanged;

    /// <summary>Changes the available complete decoded image; null while decoding or changing files.</summary>
    internal event Action<FilesPngImage?>? PngChanged;

    /// <summary>Uses the window's language for the text below the picture.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization) => _localization = localization;

    /// <summary>Decodes and shows a bitmap file, and offers its width controls.</summary>
    /// <param name="node">A bitmap file node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="token">Live while the node is shown.</param>
    /// <returns>Completion after the first decode was shown or canceled.</returns>
    internal Task ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        if (_disposed || _rows.Get(node, tree) is not { } row)
        {
            _image.Clear();
            BindInfo("Status.BitmapPreviewFailed", string.Empty);
            return Task.CompletedTask;
        }

        _node = node;
        _row = row;
        _shown = token;
        ShowWidthControls(row);
        return StartDecode(row, debounce: false, widthChanged: false);
    }

    /// <summary>Stops decoding the shown bitmap, waits for decodes still running, and hides the width controls.</summary>
    /// <returns>Completion after no worker reads the bitmap any more.</returns>
    internal async Task StopAsync()
    {
        _revision++;
        _displayedPng = null;
        PngChanged?.Invoke(null);
        _node = null;
        _row = null;
        _shown = CancellationToken.None;
        _work?.Cancel();
        _panel.Visibility = Visibility.Collapsed;
        ClearFrameChoices();
        var pending = _pending;
        _pending = Task.CompletedTask;
        // A decode reports its own failure in the text below the picture and never faults.
        await pending;
    }

    /// <summary>Stops following the controls.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _displayedPng = null;
        _image.FrameChanged -= OnFrameChanged;
        _width.ValueChanged -= OnWidthValueChanged;
        _auto.Checked -= OnAutoChanged;
        _auto.Unchecked -= OnAutoChanged;
        _work?.Cancel();
    }

    /// <summary>Starts the newest decode of the shown bitmap; an older one is canceled.</summary>
    /// <param name="row">The shown bitmap.</param>
    /// <param name="debounce">Whether to wait briefly first, while the person is still typing a width.</param>
    /// <param name="widthChanged">Whether the person changed the width, so the tile is out of date.</param>
    /// <returns>Completion of this decode.</returns>
    private Task StartDecode(FilesBitmapRow row, bool debounce, bool widthChanged)
    {
        var work = Begin();
        var task = DecodeAsync(row, work, debounce, widthChanged);
        _pending = Task.WhenAll(_pending, task);
        return task;
    }

    /// <summary>Cancels the decode in progress and makes the token of the next one.</summary>
    /// <returns>The next decode's cancellation, linked to the shown node's token.</returns>
    private CancellationTokenSource Begin()
    {
        _work?.Cancel();
        var work = CancellationTokenSource.CreateLinkedTokenSource(_shown);
        _work = work;
        return work;
    }

    /// <summary>Decodes the top image, or a GIF's first frame, and shows it unless a newer decode replaced this one.</summary>
    /// <param name="row">The shown bitmap.</param>
    /// <param name="work">This decode's cancellation, disposed here.</param>
    /// <param name="debounce">Whether to wait briefly first.</param>
    /// <param name="widthChanged">Whether to report the changed width afterwards.</param>
    /// <returns>Completion; failures are shown below the picture.</returns>
    private async Task DecodeAsync(FilesBitmapRow row, CancellationTokenSource work, bool debounce, bool widthChanged)
    {
        var token = work.Token;
        var revision = ++_revision;
        var node = _node;
        _displayedPng = null;
        PngChanged?.Invoke(null);
        ClearFrameChoices();
        _image.SetLoading(true);
        SetInfo(string.Empty);
        try
        {
            if (debounce)
            {
                await Task.Delay(WidthDebounceMilliseconds, token);
            }

            var preview = await Task.Run(
                () => BitmapPreviewLoader.Decode(row.Source, row.FileName, row.EffectiveWidth(token), token), token);
            if (token.IsCancellationRequested || revision != _revision)
            {
                return;
            }

            ShowWidthValue(row);
            if (preview.Image is { } image)
            {
                _image.SetSource(image);
                _frameDiagnostic = preview.Diagnostic;
                if (preview.Frames is { FrameCount: > 0 } frames)
                {
                    _hasFrames = true;
                    _frameOptions = Enumerable.Range(0, frames.FrameCount)
                        .Select(static index => new ImageFrameOption(index)).ToArray();
                    _image.SetFrames(_frameOptions);
                }

                if (_hasFrames || _frameDiagnostic is not null)
                {
                    ShowFrameDetails(image);
                }
                else
                {
                    BindInfo(DimensionsKey(row), preview.Result.Width, preview.Result.Height);
                }
                _displayedPng = new FilesPngImage(image, Path.GetFileNameWithoutExtension(row.FileName) +
                    (_hasFrames ? "_frame_001" : string.Empty));
            }
            else
            {
                _image.Clear();
                BindInfo("Status.BitmapPreviewFailed", preview.Result.ErrorMessage ?? string.Empty);
            }

            if (widthChanged && node is not null)
            {
                WidthChanged?.Invoke(this, node);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer decode, the next selection or a closing source owns the surface.
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && revision == _revision)
            {
                _displayedPng = null;
                _image.Clear();
                BindInfo("Status.BitmapPreviewFailed", error.Message);
            }
        }
        finally
        {
            if (!token.IsCancellationRequested && revision == _revision)
            {
                _image.SetLoading(false);
                PngChanged?.Invoke(_displayedPng);
            }

            Release(work);
        }
    }

    /// <summary>Decodes a chosen GIF frame and shows it in place, keeping zoom and pan.</summary>
    /// <param name="row">The shown GIF.</param>
    /// <param name="frameIndex">A frame the picture control offers.</param>
    /// <param name="work">This decode's cancellation, disposed here.</param>
    /// <returns>Completion; a failure is shown below the picture and the previous frame stays.</returns>
    private async Task DecodeFrameAsync(FilesBitmapRow row, int frameIndex, CancellationTokenSource work)
    {
        var token = work.Token;
        var revision = ++_revision;
        PngChanged?.Invoke(null);
        _image.SetLoading(true);
        try
        {
            var image = await Task.Run(
                () => BitmapGifPreview.DecodeFrame(row.Source, frameIndex, BitmapGifPreview.DefaultPolicy, token),
                token);
            if (token.IsCancellationRequested || revision != _revision)
            {
                return;
            }

            _image.SetSource(image, preserveViewport: true);
            _displayedFrame = frameIndex;
            _displayedPng = new FilesPngImage(image, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{Path.GetFileNameWithoutExtension(row.FileName)}_frame_{frameIndex + 1:D3}"));
            ShowFrameDetails(image);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer frame, the next selection or a closing source owns the surface.
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && revision == _revision)
            {
                BindInfo("BitmapBrowser.FramePreviewFailed", frameIndex + 1, error.Message);
            }
        }
        finally
        {
            if (!token.IsCancellationRequested && revision == _revision)
            {
                // SetFrames changes the selector without raising FrameChanged; a failed decode shows the last frame again.
                _image.SetFrames(_frameOptions, _displayedFrame);
                _image.SetLoading(false);
                PngChanged?.Invoke(_displayedPng);
            }

            Release(work);
        }
    }

    /// <summary>Forgets a finished decode's cancellation.</summary>
    /// <param name="work">The finished decode's cancellation.</param>
    private void Release(CancellationTokenSource work)
    {
        if (ReferenceEquals(_work, work))
        {
            _work = null;
        }

        work.Dispose();
    }

    /// <summary>Shows the width controls for a format without a recorded width, and hides them for the others.</summary>
    /// <param name="row">The shown bitmap.</param>
    private void ShowWidthControls(FilesBitmapRow row)
    {
        if (row.HasSelfDescribedDimensions)
        {
            _panel.Visibility = Visibility.Collapsed;
            return;
        }

        _suppressWidthEvents = true;
        try
        {
            var manual = row.WidthOverride is not null;
            _auto.IsChecked = !manual;
            _width.IsEnabled = manual;
        }
        finally
        {
            _suppressWidthEvents = false;
        }

        ShowWidthValue(row);
        _panel.Visibility = Visibility.Visible;
    }

    /// <summary>Shows the width in use in the Width box: the typed one, or the detected one once it is known.</summary>
    /// <param name="row">The shown bitmap.</param>
    private void ShowWidthValue(FilesBitmapRow row)
    {
        if (row.KnownWidth is not { } width || width <= 0)
        {
            return;
        }

        _suppressWidthEvents = true;
        try
        {
            _width.Value = width;
        }
        finally
        {
            _suppressWidthEvents = false;
        }
    }

    /// <summary>Returns to the detected width, or takes the width in the box, and decodes again.</summary>
    /// <param name="sender">The Auto check box.</param>
    /// <param name="args">Unused.</param>
    private void OnAutoChanged(object sender, RoutedEventArgs args)
    {
        if (_disposed || _suppressWidthEvents || _row is not { } row)
        {
            return;
        }

        var automatic = _auto.IsChecked == true;
        _width.IsEnabled = !automatic;
        row.WidthOverride = automatic || !double.IsFinite(_width.Value)
            ? null
            : (int)Math.Clamp(_width.Value, FilesBitmapRow.MinimumWidth, FilesBitmapRow.MaximumWidth);
        ShowWidthValue(row);
        _ = StartDecode(row, debounce: false, widthChanged: true);
    }

    /// <summary>Takes a typed width and decodes again after a short pause, so typing does not decode per digit.</summary>
    /// <param name="sender">The Width box.</param>
    /// <param name="args">The new value.</param>
    private void OnWidthValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_disposed || _suppressWidthEvents || !double.IsFinite(args.NewValue) || _row is not { } row ||
            _auto.IsChecked == true)
        {
            return;
        }

        row.WidthOverride = (int)Math.Clamp(args.NewValue, FilesBitmapRow.MinimumWidth, FilesBitmapRow.MaximumWidth);
        _ = StartDecode(row, debounce: true, widthChanged: true);
    }

    /// <summary>Decodes the frame the person chose in the picture control.</summary>
    /// <param name="sender">The picture control.</param>
    /// <param name="frameIndex">The chosen frame.</param>
    private void OnFrameChanged(object? sender, int frameIndex)
    {
        if (_disposed || !_hasFrames || _row is not { } row ||
            !Array.Exists(_frameOptions, option => option.Index == frameIndex))
        {
            return;
        }

        var task = DecodeFrameAsync(row, frameIndex, Begin());
        _pending = Task.WhenAll(_pending, task);
    }

    /// <summary>Shows the frame's size and number, and why further frames were not found when that is known.</summary>
    /// <param name="image">The decoded frame.</param>
    private void ShowFrameDetails(DecodedImage image)
    {
        if (_frameDiagnostic is { } diagnostic)
        {
            BindInfo("BitmapBrowser.FrameDimensionsLimited", image.Width, image.Height, _displayedFrame + 1,
                diagnostic);
        }
        else
        {
            BindInfo("BitmapBrowser.FrameDimensions", image.Width, image.Height, _displayedFrame + 1);
        }
    }

    /// <summary>Forgets the frames of the previous picture.</summary>
    private void ClearFrameChoices()
    {
        _hasFrames = false;
        _frameOptions = [];
        _displayedFrame = 0;
        _frameDiagnostic = null;
        if (!_disposed)
        {
            _image.SetFrames([]);
        }
    }

    /// <summary>The catalogue text that says where the shown width came from.</summary>
    /// <param name="row">The shown bitmap.</param>
    /// <returns>The key for header, typed or detected dimensions.</returns>
    private static string DimensionsKey(FilesBitmapRow row)
    {
        if (row.HasSelfDescribedDimensions)
        {
            return "BitmapBrowser.HeaderDimensions";
        }

        return row.WidthOverride is not null ? "BitmapBrowser.ManualDimensions" : "BitmapBrowser.AutoDimensions";
    }

    /// <summary>Shows a text that is data, not a catalogue expression.</summary>
    /// <param name="text">The text.</param>
    private void SetInfo(string text)
    {
        if (_localization is { } localization)
        {
            localization.SetRaw(_info, TextBlock.TextProperty, text);
        }
        else
        {
            _info.Text = text;
        }
    }

    /// <summary>Shows a catalogue text in the window's live language.</summary>
    /// <param name="key">The catalogue key.</param>
    /// <param name="arguments">The text's values.</param>
    private void BindInfo(string key, params object?[] arguments)
    {
        if (_localization is { } localization)
        {
            localization.Bind(_info, TextBlock.TextProperty, key, arguments);
        }
    }
}
