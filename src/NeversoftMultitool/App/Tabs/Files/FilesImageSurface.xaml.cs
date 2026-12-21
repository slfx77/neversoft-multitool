// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The picture surface of the Files preview: one picture control with the text below it, and between them the
///     controls the shown picture needs: a sequence panel for a J2ME sprite table or a GBC cart, or Width and Auto
///     for a bitmap without a recorded width. Textures are shown by <see cref="TexturePreviewLoader" /> and bitmaps
///     by <see cref="FilesBitmapPreview" />, each as its own Explore view shows them.
/// </summary>
/// <remarks>
///     Use on the UI thread. While a picture is shown the surface holds the lease of its file; the host's
///     <see cref="IFilesPreviewSurface.ClearAsync" /> releases it after every read of the file has finished.
/// </remarks>
public sealed partial class FilesImageSurface : UserControl, IFilesPreviewSurface, IAsyncDisposable
{
    private readonly CancellationTokenSource _saveLifetime = new();
    private FilesBitmapPreview? _bitmaps;
    private bool _disposed;
    private Task? _disposal;
    private IAsyncDisposable? _input;
    private LocalizationController? _localization;
    private string? _originalPath;
    private FilesPngImage? _png;
    private Task _saving = Task.CompletedTask;
    private bool _savingPng;
    private Func<ScopedWindowWorkflowServices?>? _status;
    private TexturePreviewLoader? _textures;

    /// <summary>Creates the surface; <see cref="Configure" /> connects it before the first picture.</summary>
    public FilesImageSurface()
    {
        InitializeComponent();
        SavePng.Click += OnSavePngClick;
    }

    /// <summary>Raised after a bitmap was decoded at a width the person changed: the node whose tile is out of date.</summary>
    internal event EventHandler<BrowseNode>? BitmapWidthChanged;

    /// <inheritdoc />
    FilesPreviewSurface IFilesPreviewSurface.Kind => FilesPreviewSurface.Image;

    /// <inheritdoc />
    UIElement IFilesPreviewSurface.Element => this;

    /// <summary>Connects the rows the surface shares with the member listing and the tile pictures.</summary>
    /// <param name="textures">The texture rows.</param>
    /// <param name="bitmaps">The bitmap rows.</param>
    /// <param name="status">The window status of this pane, which a sequence panel's Save reports to.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The surface is already connected.</exception>
    internal void Configure(FilesTextureRows textures, FilesBitmapRows bitmaps,
        Func<ScopedWindowWorkflowServices?> status)
    {
        ArgumentNullException.ThrowIfNull(textures);
        ArgumentNullException.ThrowIfNull(bitmaps);
        ArgumentNullException.ThrowIfNull(status);
        if (_textures is not null)
        {
            throw new InvalidOperationException("The Files picture surface is already connected.");
        }

        var handset = new Thps4J2MeSequencePreview(HandsetSequencePanel, HandsetSequence, HandsetStep,
            SaveHandsetStep, SaveHandsetSequence, Picture, status);
        var gbc = new GbcThps3SequencePreview(GbcSequencePanel, GbcSequence, GbcSequenceStep, SaveGbcSequenceStep,
            Picture, status);
        _textures = new TexturePreviewLoader(Picture, PictureInfo, handset, gbc, textures);
        _bitmaps = new FilesBitmapPreview(Picture, PictureInfo, BitmapWidthPanel, BitmapWidth, BitmapAutoWidth,
            bitmaps);
        _bitmaps.WidthChanged += OnBitmapWidthChanged;
        _bitmaps.PngChanged += OnPngChanged;
        _textures.PngChanged += OnPngChanged;
        _status = status;
    }

    /// <summary>Uses the window's language for the picture control and the text below it.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (_disposed || _localization is not null)
        {
            return;
        }

        _localization = localization;
        Picture.SetLocalization(localization);
        _textures?.Initialize(localization);
        _bitmaps?.Initialize(localization);
    }

    /// <inheritdoc />
    bool IFilesPreviewSurface.CanShow(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        if (_disposed || _textures is null || node.IsFolder || (node.Media & FilesThumbnailLanes.Pictures) == 0)
        {
            return false;
        }

        // A member is read from its container's bytes.
        var file = node.Origin is MemberOrigin member ? member.Container : node;
        try
        {
            return BrowseAssetSources.Create(file, tree) is not null;
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            // The source is closing; Contents or the next selection takes over.
            return false;
        }
    }

    /// <inheritdoc />
    async Task IFilesPreviewSurface.ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        // The host does not retire a surface it shows again, so the previous picture's reads end here.
        await ReleaseAsync();
        if (_disposed || _textures is not { } textures || _bitmaps is not { } bitmaps ||
            token.IsCancellationRequested)
        {
            return;
        }

        var originalPath = BrowseAssetSources.PhysicalInputPath(node, tree);
        var lease = AcquireLease(node, tree);
        if (lease is null)
        {
            Picture.Clear();
            _localization?.Bind(PictureInfo, TextBlock.TextProperty, "Status.TexturePreviewUnavailable");
            return;
        }

        _originalPath = originalPath;

        if (FilesThumbnailLanes.IsTexture(node.Media))
        {
            // A streamed texture read that fails leaves inputs to retire before the lease; the input keeps that order.
            var input = new PvrPreviewInput(lease);
            _input = input;
            await textures.ShowAsync(node, tree, input.CaptureFailure, token);
        }
        else
        {
            _input = lease;
            await bitmaps.ShowAsync(node, tree, token);
        }
    }

    /// <inheritdoc />
    async ValueTask IFilesPreviewSurface.ClearAsync()
    {
        await ReleaseAsync();
        if (_disposed)
        {
            return;
        }

        Picture.Clear();
        Picture.SetLoading(false);
        if (_localization is { } localization)
        {
            localization.SetRaw(PictureInfo, TextBlock.TextProperty, string.Empty);
        }
        else
        {
            PictureInfo.Text = string.Empty;
        }
    }

    /// <summary>Stops following the controls and drains an admitted PNG save.</summary>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        var cleanup = new FilesCleanup();
        cleanup.Run(_saveLifetime.Cancel);
        SavePng.Click -= OnSavePngClick;
        _png = null;
        if (_bitmaps is { } bitmaps)
        {
            bitmaps.WidthChanged -= OnBitmapWidthChanged;
            bitmaps.PngChanged -= OnPngChanged;
            cleanup.Run(bitmaps.Dispose);
        }
        if (_textures is { } textures)
        {
            textures.PngChanged -= OnPngChanged;
            cleanup.Run(textures.Dispose);
        }
        await cleanup.RunAsync(() => _saving);
        cleanup.Run(_saveLifetime.Dispose);
        cleanup.ThrowIfFailed("The Files image preview could not be retired.");
    }

    private void OnPngChanged(FilesPngImage? png)
    {
        if (_disposed)
        {
            return;
        }
        _png = png;
        SavePng.Visibility = png is not null ? Visibility.Visible : Visibility.Collapsed;
        SavePng.IsEnabled = png is not null && !_savingPng;
    }

    private void OnSavePngClick(object sender, RoutedEventArgs args)
    {
        if (!_disposed && !_savingPng && _status?.Invoke() is { } status && _png is { } png)
        {
            _saving = SavePngAsync(png, _originalPath, status, _saveLifetime.Token);
        }
    }

    private async Task SavePngAsync(FilesPngImage png, string? originalPath, ScopedWindowWorkflowServices status,
        CancellationToken token)
    {
        _savingPng = true;
        SavePng.IsEnabled = false;
        try
        {
            var invalid = Path.GetInvalidFileNameChars();
            var name = new string(png.SuggestedName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
            var description = status.Localization.Language.Catalog.GetString("Files.Extraction.Format.Png");
            var target = await status.PickSaveFileAsync(name.Length > 0 ? name : "image", description, [".png"], token);
            if (target is null || token.IsCancellationRequested)
            {
                return;
            }

            await Task.Run(() => png.Save(target, originalPath, token), token);
            if (!token.IsCancellationRequested)
            {
                status.SetStatusResource("Files.Image.PngSaved", target);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                status.SetStatusResource("Files.Image.PngSaveFailed", error.Message);
            }
        }
        finally
        {
            _savingPng = false;
            if (!_disposed)
            {
                SavePng.IsEnabled = _png is not null;
            }
        }
    }

    /// <summary>The lease that keeps a node's bytes readable while it is shown, or null when its source is closing.</summary>
    /// <param name="node">The node to show.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The lease, or null.</returns>
    private static MediaInputLease? AcquireLease(BrowseNode node, BrowseTree tree)
    {
        try
        {
            return BrowseAssetSources.AcquireLease(node, tree);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            // The source is closing or was replaced; nothing of it is read any more.
            return null;
        }
    }

    /// <summary>
    ///     Ends every read of the shown picture, then releases its lease. A lease that fails to release stays, so the
    ///     next call tries it again.
    /// </summary>
    /// <returns>Completion after the lease was released.</returns>
    private async Task ReleaseAsync()
    {
        _originalPath = null;
        OnPngChanged(null);
        if (_bitmaps is { } bitmaps)
        {
            await bitmaps.StopAsync();
        }

        _textures?.Clear();
        if (_input is { } input)
        {
            await input.DisposeAsync();
            if (ReferenceEquals(_input, input))
            {
                _input = null;
            }
        }
    }

    /// <summary>Forwards a changed bitmap width.</summary>
    /// <param name="sender">The bitmap preview.</param>
    /// <param name="node">The bitmap's node.</param>
    private void OnBitmapWidthChanged(object? sender, BrowseNode node) => BitmapWidthChanged?.Invoke(this, node);
}
