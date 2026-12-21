// SPDX-License-Identifier: 0BSD

using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     Shows a texture on the Files picture surface as the Textures view shows it: a texture file shows its first
///     texture, or its sequence panel when it is a J2ME sprite table or a GBC cart with sequences; a member shows
///     its own texture; palette and mip levels come from the same read. The flow is the Textures view's
///     LoadTexturePreviewAsync with Files' nodes in place of its rows.
/// </summary>
/// <remarks>
///     Use on the UI thread; decoding runs on workers under the lease the caller holds while the texture is shown.
///     Only the caller's newest request reaches <see cref="ShowAsync" />, and the previous one has returned.
/// </remarks>
internal sealed class TexturePreviewLoader : IDisposable
{
    private readonly GbcThps3SequencePreview _gbc;
    private readonly Thps4J2MeSequencePreview _handset;
    private readonly ImagePreviewControl _image;
    private readonly TextBlock _info;
    private readonly FilesTextureRows _rows;
    private bool _disposed;
    private IReadOnlyList<DecodedImage> _images = [];
    private LocalizationController? _localization;
    private ScenePalette? _palette;
    private string? _pngName;
    private string? _pngCompanionPath;

    /// <summary>The texture and authored mip available to Save PNG, or null on sequence views and failures.</summary>
    internal event Action<FilesPngImage?>? PngChanged;

    /// <summary>Connects the picture, the text below it and the two sequence panels.</summary>
    /// <param name="image">The picture control, shared with the bitmap preview.</param>
    /// <param name="info">The text below the picture.</param>
    /// <param name="handset">The J2ME sequence panel.</param>
    /// <param name="gbc">The GBC sequence panel.</param>
    /// <param name="rows">The texture rows shared with the member listing and the tile pictures.</param>
    internal TexturePreviewLoader(ImagePreviewControl image, TextBlock info, Thps4J2MeSequencePreview handset,
        GbcThps3SequencePreview gbc, FilesTextureRows rows)
    {
        _image = image;
        _info = info;
        _handset = handset;
        _gbc = gbc;
        _rows = rows;
        image.MipLevelChanged += OnMipLevelChanged;
    }

    /// <summary>Uses the window's language for the text below the picture.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization) => _localization = localization;

    /// <summary>Decodes and shows a texture file or member.</summary>
    /// <param name="node">A texture file, container or member node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="captureInputFailure">
    ///     Receives every failure before it becomes a message, so the caller retires what a streamed read left open
    ///     before it releases the lease.
    /// </param>
    /// <param name="token">Live while the node is shown.</param>
    /// <returns>Completion after the picture and its channel conversion are shown, or after cancellation.</returns>
    internal async Task ShowAsync(BrowseNode node, BrowseTree tree, Action<Exception> captureInputFailure,
        CancellationToken token)
    {
        Clear();
        if (_disposed || !_rows.TryResolve(node, tree, out var parent, out var texture))
        {
            _image.Clear();
            BindInfo("Status.TexturePreviewUnavailable");
            return;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            _image.SetLoading(true);
            SetInfo(string.Empty);
            var lifetime = tree.Snapshot.CancellationToken;
            if (texture is null)
            {
                await Task.Run(() => TextureContainerChildren.Ensure(parent, captureInputFailure, token), token);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (parent.Format == TextureFileFormat.Thps4J2MeSprites)
                {
                    var sheet = await Task.Run(() => Thps4J2MeTextureSet.Open(parent.Source, token), token);
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (sheet.Sequences.Count > 0)
                    {
                        _handset.Show(sheet, lifetime);
                        return;
                    }
                }
                else if (parent.Format == TextureFileFormat.GbcImages)
                {
                    var clips = await Task.Run(() => GbcThps3SpriteStepSequence.LoadPreviews(parent.Source, token),
                        token);
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (clips.Count > 0)
                    {
                        _gbc.Show(parent.Source, clips, lifetime);
                        return;
                    }
                }

                texture = parent.CachedChildren?.FirstOrDefault();
                if (texture is null)
                {
                    _image.Clear();
                    BindInfo("Status.TexturePreviewUnavailable");
                    return;
                }
            }

            var shown = texture;
            var paletteLocation = parent.Format is TextureFileFormat.NdsTextureBank or TextureFileFormat.Psx
                ? PaletteLocation(node, tree, shown.Index)
                : null;
            var result = await Task.Run(
                () => TextureTabTextureOperations.GetPreviewImages(parent.Source, shown.Index, parent.Format,
                    paletteLocation, token), token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (result is { } preview && preview.Images.Count > 0)
            {
                _images = preview.Images;
                _palette = preview.Palette;
                _pngName = Path.GetFileNameWithoutExtension(parent.FileName);
                if (parent.Format != TextureFileFormat.StandardImage)
                {
                    _pngName += string.Create(CultureInfo.InvariantCulture, $"_texture_{shown.Index:D3}");
                }
                _pngCompanionPath = preview.CompanionPath;
                _image.SetSource(preview.Images[0]);
                _image.SetPalette(preview.Palette);
                _image.SetMipLevels(preview.Images.Select(static (image, level) =>
                    new ImageMipOption(level, image.Width, image.Height)));
                SetInfo($"{shown.PaletteType}\n{shown.NameDisplay}"
                        + (shown.AnchorDisplay is { } anchor ? $"\n{anchor}" : string.Empty));
            }
            else
            {
                _image.Clear();
                BindInfo("Status.TexturePreviewUnavailable");
            }
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            captureInputFailure(error);
            // The next selection owns the surface.
        }
        catch (Exception error)
        {
            captureInputFailure(error);
            if (!token.IsCancellationRequested)
            {
                Clear();
                _image.Clear();
                BindInfo("Status.TexturePreviewFailed", error.Message);
            }
        }
        finally
        {
            try
            {
                await _image.ChannelUpdate;
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    _image.SetLoading(false);
                    PublishPng(_image.SelectedMipLevel);
                }
            }
        }
    }

    /// <summary>
    ///     Forgets the decoded levels, their palette and level choices, and hides the sequence panels. The picture
    ///     itself stays until the next one replaces it or the caller clears the control.
    /// </summary>
    internal void Clear()
    {
        Forget();
        if (!_disposed)
        {
            _image.SetPalette(null);
            _image.SetMipLevels([]);
        }
    }

    /// <summary>Stops following the picture control.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _image.MipLevelChanged -= OnMipLevelChanged;
        Forget();
    }

    /// <summary>Drops the decoded levels and hides the sequence panels.</summary>
    private void Forget()
    {
        _images = [];
        _palette = null;
        _pngName = null;
        _pngCompanionPath = null;
        PngChanged?.Invoke(null);
        _handset.Clear();
        _gbc.Clear();
    }

    /// <summary>
    ///     Where a palette comes from: the texture file's exact occurrence in this source generation and the
    ///     texture's index, as the Textures view records it.
    /// </summary>
    /// <param name="node">The shown file or member.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="textureIndex">The texture's index in its file.</param>
    /// <returns>The location.</returns>
    /// <exception cref="InvalidOperationException">The file's occurrence is not known.</exception>
    private static SceneSourceLocation PaletteLocation(BrowseNode node, BrowseTree tree, int textureIndex)
    {
        var file = node.Origin is MemberOrigin member ? member.Container : node;
        var reference = BrowseAssetSources.ReferenceOf(file, tree)
                        ?? throw new InvalidOperationException("The palette bank has no retained asset occurrence.");
        return new SceneSourceLocation(
            string.Create(CultureInfo.InvariantCulture, $"{tree.Snapshot.Generation}:{reference.SourceId}"),
            string.Create(CultureInfo.InvariantCulture, $"texture:{textureIndex}"), assetReference: reference);
    }

    /// <summary>Shows an already decoded level while keeping channel, zoom and pan.</summary>
    /// <param name="sender">The picture control.</param>
    /// <param name="level">The level selected in the control.</param>
    private void OnMipLevelChanged(object? sender, int level)
    {
        if (_disposed || (uint)level >= (uint)_images.Count)
        {
            return;
        }

        _image.SetSource(_images[level], preserveViewport: true);
        _image.SetPalette(_palette);
        PublishPng(level);
    }

    private void PublishPng(int level) => PngChanged?.Invoke(_pngName is { } name && (uint)level < (uint)_images.Count
        ? new FilesPngImage(_images[level], name + (_images.Count > 1
            ? string.Create(CultureInfo.InvariantCulture, $"_mip_{level:D2}") : string.Empty), _pngCompanionPath)
        : null);

    /// <summary>Shows a text that is data, not a catalogue expression: the texture's palette type and name.</summary>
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
