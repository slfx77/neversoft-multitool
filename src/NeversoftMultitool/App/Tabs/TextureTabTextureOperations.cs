using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Font;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture.Gba;
using NeversoftMultitool.Core.Formats.Texture.N64;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using NeversoftMultitool.Core.QbKey;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool;

internal static class TextureTabTextureOperations
{
    // A DS texture bank is named by the loader's own template. Keying on the whole
    // suffix rather than the bare .bin every DS asset carries costs nothing: every
    // content-valid bank in all three carts has this name — 94/94, 46/46 and 77/77 —
    // so admitting bare .bin would add ~13,000 rejected rows per cart for no gain.
    private const string NdsTextureBankSuffix = ".textureinfo.bin";

    private static readonly string[] CompoundTextureExtensions = TextureSourceDecoding.CompoundTextureExtensions;

    private static readonly string[] N64TexExtensions = [".tex.n64"];

    // .stex = THAW level/zone textures: DXT containers on PC, zone TEX on PS2 —
    // ParseXbxTextures dispatches by content, mirroring the CLI xbxtex/ps2tex routing.
    private static readonly string[] XboxTexExtensions =
        [".tex.xbx", ".tex.wpc", ".stex", Thps4PcDatTextureFile.Suffix];

    private static readonly string[] XboxImgExtensions = [".img.xbx", ".img.wpc", ".img.xen"];

    private static readonly string[] Ps3ImgExtensions = [".img.ps3"];

    // .tex.psp/.img.psp ride the PS2 route: PSP TEX is the PS2 v5 format
    // verbatim; Remix/P8 PSP IMG is content-discriminated to PspImgFile.
    private static readonly string[] Ps2TexExtensions =
        [".tex.ps2", ".img.ps2", ".tex.psp", ".img.psp", ".tex", ".img"];

    public static bool IsTextureFile(string path)
    {
        var name = Path.GetFileName(path);
        if (Thps4J2MeSpriteFile.IsSpriteTable(name)) return true;
        if (InfospaceImageBank.IsCandidateFileName(name))
        {
            return true;
        }

        if (TextureSourceDecoding.IsSingleImageFileName(name) || FntFile.HasFileName(name))
        {
            return true;
        }

        if (Thps4PcDatImageFile.IsCandidateFileName(name))
        {
            return true;
        }

        if (FormatProbeTexture.IsNgcTextureFileName(name))
        {
            return true;
        }

        if (OrdinalFileName.HasAnySuffix(name, CompoundTextureExtensions))
        {
            return true;
        }

        if (OrdinalFileName.HasSuffix(name, NdsTextureBankSuffix))
        {
            return true;
        }

        var ext = Path.GetExtension(path);
        return ext.Equals(".psx", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".pvr", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".tex", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".img", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".gba", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".gbc", StringComparison.OrdinalIgnoreCase);
    }

    public static TextureFileFormat ClassifyFormat(string fileName)
    {
        if (Thps4J2MeSpriteFile.IsSpriteTable(fileName)) return TextureFileFormat.Thps4J2MeSprites;
        if (InfospaceImageBank.IsCandidateFileName(fileName))
        {
            return TextureFileFormat.InfospaceImages;
        }

        if (TextureSourceDecoding.IsSingleImageFileName(fileName))
        {
            return TextureFileFormat.StandardImage;
        }

        if (Thps4PcDatImageFile.IsCandidateFileName(fileName))
        {
            return TextureFileFormat.Thps4PcDatImg;
        }

        if (OrdinalFileName.HasAnySuffix(fileName, N64TexExtensions))
        {
            return TextureFileFormat.N64Tex;
        }
        if (FntFile.HasFileName(fileName))
        {
            return TextureFileFormat.Fnt;
        }

        if (OrdinalFileName.HasSuffix(fileName, NdsTextureBankSuffix))
        {
            return TextureFileFormat.NdsTextureBank;
        }

        if (OrdinalFileName.HasSuffix(fileName, ".gba"))
        {
            return TextureFileFormat.GbaImage;
        }

        if (OrdinalFileName.HasSuffix(fileName, ".gbc"))
        {
            return TextureFileFormat.GbcImages;
        }

        if (OrdinalFileName.HasAnySuffix(fileName, Ps3ImgExtensions))
        {
            return TextureFileFormat.Ps3Img;
        }

        if (FormatProbeTexture.IsNextGenTextureFileName(fileName))
        {
            return TextureFileFormat.NextGenTex;
        }

        if (FormatProbeTexture.IsNgcTextureFileName(fileName))
        {
            return TextureFileFormat.NgcTex;
        }

        if (OrdinalFileName.HasAnySuffix(fileName, XboxTexExtensions))
        {
            return TextureFileFormat.XbxTex;
        }

        if (OrdinalFileName.HasAnySuffix(fileName, XboxImgExtensions))
        {
            return TextureFileFormat.XbxImg;
        }

        if (OrdinalFileName.HasAnySuffix(fileName, Ps2TexExtensions))
        {
            return TextureFileFormat.Ps2Tex;
        }

        if (OrdinalFileName.HasSuffix(fileName, ".pvr"))
        {
            return TextureFileFormat.Pvr;
        }

        return TextureFileFormat.Psx;
    }

    /// <summary>Counts supported textures using the same portable parser and original source occurrence.</summary>
    /// <param name="source">The caller-retained source whose input cleanup precedes source release.</param>
    /// <param name="format">The previously detected format, without additional inference.</param>
    /// <returns>The existing decoded-texture count.</returns>
    public static int CountTextures(AssetSource source, TextureFileFormat format) =>
        CountTextures(source, format, CancellationToken.None);

    /// <summary>Counts through portable decoding with cancellation and retained PVR input failures.</summary>
    /// <param name="source">The original source or archive occurrence, retained through marked cleanup.</param>
    /// <param name="format">The existing detected format whose count semantics remain unchanged.</param>
    /// <param name="token">Cancels source reads and parsing before count publication.</param>
    /// <returns>The existing decoded-texture count, including a parser's recovered zero.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Reading or retirement fails; the caller must retain marked texture inputs.</exception>
    /// <remarks>PVR and standard-image counting avoid a complete encoded byte array; decoded surfaces remain allocated.</remarks>
    public static int CountTextures(AssetSource source, TextureFileFormat format, CancellationToken token) =>
        TextureSourceDecoding.CountTextures(source, format, token);

    /// <summary>Uses bounded original-source decoding for selected PVR and standard-image child discovery.</summary>
    /// <param name="parent">The exact parent row whose source and archive occurrence remain caller-retained.</param>
    /// <param name="token">Cancels streamed cursor preparation, decoding reads and completed-result publication.</param>
    /// <returns>The unchanged child identity and metadata for streamed images, or the existing child list for other formats.</returns>
    /// <exception cref="OperationCanceledException">The selected streamed image request is canceled before publication.</exception>
    /// <exception cref="IOException">Reading or input cleanup fails; the caller captures marked cleanup before normalization.</exception>
    /// <remarks>The caller retains its source lease through failed cleanup. Other format parsing keeps its existing path.</remarks>
    public static List<PsxTextureEntry> EnumerateSelectedChildren(PsxFileEntry parent, CancellationToken token)
    {
        if (parent.Format == TextureFileFormat.Pvr)
        {
            return BuildPvrEntries(PvrFileDecoder.DecodeToRgba(parent.Source, token), parent);
        }
        if (parent.Format == TextureFileFormat.StandardImage)
        {
            return BuildStandardImageEntries(TextureSourceDecoding.ParseStandardImage(parent.Source, token), parent);
        }
        return EnumerateChildren(parent);
    }

    /// <summary>Preserves original child identities while standard images decode from the source cursor.</summary>
    /// <param name="parent">The original source and parent whose children retain their original indexes and checks.</param>
    /// <returns>The existing format-specific children without a whole encoded array for standard images.</returns>
    /// <remarks>The caller retains source ownership and captures marked cleanup before normalizing failures.
    /// Other formats keep their existing byte-reader and companion behavior.</remarks>
    public static List<PsxTextureEntry> EnumerateChildren(PsxFileEntry parent)
    {
        var source = parent.Source;
        if (parent.Format == TextureFileFormat.Thps4J2MeSprites)
        {
            return Thps4J2MeTextureSet.Read(source).Select((sprite, index) => new PsxTextureEntry
            {
                Parent = parent, NameHash = 0, Index = index, ResolvedName = $"Sprite {sprite.Index}",
                PaletteType = "RGBA", ImageKind = "sprite", Width = sprite.Width, Height = sprite.Height,
                SourceFrameIndex = sprite.Index, PixelOriginOffsetX = sprite.X, PixelOriginOffsetY = sprite.Y
            }).ToList();
        }
        if (parent.Format == TextureFileFormat.GbcImages)
        {
            return BuildGbcImageEntries(GbcTextureSourceCache.Get(source), parent);
        }

        if (parent.Format == TextureFileFormat.StandardImage)
        {
            return BuildStandardImageEntries(TextureSourceDecoding.ParseStandardImage(source), parent);
        }

        var data = source.ReadBytes();
        return parent.Format switch
        {
            TextureFileFormat.InfospaceImages => BuildPs2Entries(InfospaceImageBank.Parse(data), parent),
            TextureFileFormat.Ps2Tex => BuildPs2Entries(Ps2TextureParser.Parse(data), parent),
            TextureFileFormat.NgcTex => BuildNgcEntries(NgcTexFile.Parse(data), parent),
            TextureFileFormat.NextGenTex => BuildNextGenEntries(source, data, parent),
            TextureFileFormat.Ps3Img => BuildPs3ImgEntries(source, data, parent),
            TextureFileFormat.XbxTex or TextureFileFormat.XbxImg or TextureFileFormat.Thps4PcDatImg =>
                BuildXboxEntries(data, parent),
            TextureFileFormat.Pvr => BuildPvrEntries(data, parent),
            TextureFileFormat.N64Tex => BuildN64Entries(data, parent),
            TextureFileFormat.Fnt => BuildFntEntries(data, parent),
            TextureFileFormat.GbaImage => BuildGbaEntries(data, parent),
            TextureFileFormat.NdsTextureBank => BuildNdsEntries(source, data, parent),
            _ => BuildPsxEntries(data, parent)
        };
    }

    /// <summary>Returns original decoded surfaces and applicable source palettes from the same selected read.</summary>
    /// <param name="source">The retained source, read through the existing format decoder.</param>
    /// <param name="textureIndex">The original container ordinal; standalone N64/PVR records have only ordinal zero.</param>
    /// <param name="format">The already classified source format.</param>
    /// <param name="paletteLocation">The retained bank occurrence and texture ordinal for DS source palettes; other formats may pass null.</param>
    /// <param name="token">Cancellation checked before decoding and before returning its images.</param>
    /// <returns>
    ///     Borrowed straight-RGBA images in authored level order with an independent immutable source palette and
    ///     any resolved loose texel companion needed by the selected record,
    ///     or null when no preview is available. No additional pixel buffers or mip levels are generated.
    /// </returns>
    /// <exception cref="OperationCanceledException">The preview was canceled before publication.</exception>
    /// <exception cref="InvalidDataException">Decoded N64 levels do not have their canonical zero-based identities.</exception>
    public static (IReadOnlyList<DecodedImage> Images, ScenePalette? Palette, string? CompanionPath)? GetPreviewImages(
        AssetSource source, int textureIndex, TextureFileFormat format, SceneSourceLocation? paletteLocation,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (format == TextureFileFormat.NdsTextureBank)
        {
            ArgumentNullException.ThrowIfNull(paletteLocation);
            var decoded = NdsTextureCompanions.ReadPreview(source, source.ReadBytes(), textureIndex, token);
            if (decoded is not { } nds)
            {
                return null;
            }
            var palette = NdsTextureDecoder.DescribePalette(nds.Entry, paletteLocation);
            token.ThrowIfCancellationRequested();
            return ([new DecodedImage(nds.Entry.Width, nds.Entry.Height, nds.Rgba)], palette,
                source.TryResolveCompanionPath(NdsTextureCompanions.TexelName(nds.Entry.PixelId)));
        }
        if (format == TextureFileFormat.Psx)
        {
            ArgumentNullException.ThrowIfNull(paletteLocation);
            var preview = PsxLibraryLookup.ExtractPreviewAt(
                source.ReadBytes(), textureIndex, source.EntryName, paletteLocation);
            token.ThrowIfCancellationRequested();
            return preview is { } psx
                ? ([new DecodedImage(psx.Width, psx.Height, psx.Rgba)], psx.Palette, null)
                : null;
        }
        if (format == TextureFileFormat.StandardImage)
        {
            var standard = GetPreviewTexture(TextureSourceDecoding.ParseStandardImage(source, token), textureIndex);
            return standard is { } image ? ([new DecodedImage(image.width, image.height, image.rgba)], null, null) : null;
        }
        if (format == TextureFileFormat.Pvr)
        {
            var pvrImages = textureIndex == 0 ? PvrFileDecoder.DecodePreviewImages(source, token) : null;
            return pvrImages is null ? null : (pvrImages, null, null);
        }
        if (format != TextureFileFormat.N64Tex)
        {
            var preview = GetPreviewRgba(source, textureIndex, format, token);
            token.ThrowIfCancellationRequested();
            return preview is { } image ? ([new DecodedImage(image.width, image.height, image.rgba)], null, null) : null;
        }

        if (textureIndex != 0)
        {
            return null;
        }

        var texture = TextureSourceDecoding.TryDecodeN64(source.ReadBytes());
        token.ThrowIfCancellationRequested();
        if (texture is null || texture.MipLevels.Count == 0)
        {
            return null;
        }

        var images = new DecodedImage[texture.MipLevels.Count];
        for (var index = 0; index < images.Length; index++)
        {
            var level = texture.MipLevels[index];
            if (level.Level != index)
            {
                throw new InvalidDataException("N64 preview levels must retain their canonical identities.");
            }

            images[index] = new DecodedImage(level.Width, level.Height, level.Rgba);
        }

        token.ThrowIfCancellationRequested();
        return (images, null, null);
    }

    public static (byte[] rgba, int width, int height)? GetPreviewRgba(
        AssetSource source,
        int textureIndex,
        TextureFileFormat format)
        => GetPreviewRgba(source, textureIndex, format, CancellationToken.None);

    public static (byte[] rgba, int width, int height)? GetPreviewRgba(
        AssetSource source,
        int textureIndex,
        TextureFileFormat format,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (format == TextureFileFormat.Thps4J2MeSprites)
        {
            var sprites = Thps4J2MeTextureSet.Read(source, token);
            if ((uint)textureIndex >= sprites.Count) return null;
            var sprite = sprites[textureIndex];
            return (sprite.Pixels, sprite.Width, sprite.Height);
        }
        if (format == TextureFileFormat.GbcImages)
        {
            var catalog = GbcTextureSourceCache.Get(source, token);
            if ((uint)textureIndex >= catalog.Entries.Count)
            {
                return null;
            }

            var image = catalog.Render(textureIndex, token);
            var pixels = image.Pixels.ToArray();
            return (pixels, image.Width, image.Height);
        }

        if (format == TextureFileFormat.StandardImage)
        {
            return GetPreviewTexture(TextureSourceDecoding.ParseStandardImage(source, token), textureIndex);
        }
        var data = source.ReadBytes();
        switch (format)
        {
            case TextureFileFormat.InfospaceImages:
                return GetPreviewTexture(InfospaceImageBank.Parse(data), textureIndex);
            case TextureFileFormat.Ps2Tex:
                return GetPreviewTexture(Ps2TextureParser.Parse(data), textureIndex);
            case TextureFileFormat.NgcTex:
                return GetPreviewTexture(NgcTexFile.Parse(data), textureIndex);
            case TextureFileFormat.NextGenTex:
                return GetPreviewTexture(TextureSourceDecoding.ParseNextGenTextures(source, data), textureIndex);
            case TextureFileFormat.Ps3Img:
                return GetPreviewTexture(Ps3ImgFile.Parse(source, data), textureIndex);
            case TextureFileFormat.XbxTex:
            case TextureFileFormat.XbxImg:
            case TextureFileFormat.Thps4PcDatImg:
                return GetPreviewTexture(TextureSourceDecoding.ParseXbxTextures(data, format, source.EntryName), textureIndex);
            case TextureFileFormat.Pvr:
                return textureIndex == 0 ? PvrFileDecoder.DecodeToRgba(data) : null;
            case TextureFileFormat.N64Tex:
                {
                    if (textureIndex != 0)
                    {
                        return null;
                    }

                    var texture = TextureSourceDecoding.TryDecodeN64(data);
                    // A record remains one selectable texture. Preview its
                    // authored level zero; extraction writes any stored mips.
                    return texture != null ? (texture.Rgba, texture.Width, texture.Height) : null;
                }
            case TextureFileFormat.NdsTextureBank:
                {
                    var decoded = NdsTextureCompanions.ReadPreview(source, data, textureIndex, token);
                    return decoded is { } nds ? (nds.Rgba, nds.Entry.Width, nds.Entry.Height) : null;
                }
            case TextureFileFormat.Fnt:
                {
                    var font = TextureSourceDecoding.TryParseFnt(data, source.EntryName);
                    if (font == null || textureIndex < 0 || textureIndex >= font.Glyphs.Length)
                    {
                        return null;
                    }

                    var glyph = font.Glyphs[textureIndex];
                    return (FntAtlasBuilder.RenderGlyph(font, glyph), glyph.Width, glyph.Height);
                }
            case TextureFileFormat.GbaImage:
                {
                    var images = GbaScreenArt.Read(data);
                    if (textureIndex < 0 || textureIndex >= images.Count)
                    {
                        return null;
                    }

                    var image = images[textureIndex];
                    return (image.Rgba, image.Width, image.Height);
                }
            default:
                return PsxLibrary.ExtractTextureAt(data, textureIndex, source.EntryName);
        }
    }

    private static List<PsxTextureEntry> BuildStandardImageEntries(Ps2TexResult result, PsxFileEntry parent)
    {
        if (!result.Success)
        {
            return [];
        }

        var texture = result.Textures[0];
        return
        [
            new PsxTextureEntry
            {
                Parent = parent, Index = 0, NameHash = 0, Width = texture.Width, Height = texture.Height,
                PaletteType = texture.Name ?? "RGBA", ResolvedName = parent.FileName
            }
        ];
    }

    private static List<PsxTextureEntry> BuildPs2Entries(Ps2TexResult result, PsxFileEntry parent)
    {
        return result.Success
            ? result.Textures.Select((texture, index) => (Texture: texture, Index: index))
                .Where(item => item.Texture.Pixels != null)
                .Select(item => new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = item.Texture.Checksum,
                    Width = item.Texture.Width,
                    Height = item.Texture.Height,
                    PaletteType = Ps2TexFile.DescribePsm(item.Texture.Psm),
                    Index = item.Index,
                    ResolvedName = item.Texture.Name ?? QbKey.TryResolve(item.Texture.Checksum)
                })
                .ToList()
            : [];
    }

    private static List<PsxTextureEntry> BuildNgcEntries(Ps2TexResult result, PsxFileEntry parent)
    {
        return result.Success
            ? result.Textures.Select((texture, index) => (Texture: texture, Index: index))
                .Where(item => item.Texture.Pixels != null)
                .Select(item => new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = item.Texture.Checksum,
                    Width = item.Texture.Width,
                    Height = item.Texture.Height,
                    PaletteType = "NGC TEX",
                    Index = item.Index,
                    ResolvedName = item.Texture.Name ?? QbKey.TryResolve(item.Texture.Checksum)
                })
                .ToList()
            : [];
    }

    private static List<PsxTextureEntry> BuildXboxEntries(byte[] data, PsxFileEntry parent)
    {
        // The label reflects the decoder that actually succeeded — .stex is
        // shared between THAW PC DXT containers and PS2 zone TEX, so the
        // extension family alone must not claim "Xbox".
        var result = TextureSourceDecoding.ParseXbxTextures(data, parent.Format, parent.Source.EntryName, out var formatLabel);
        return result.Success
            ? result.Textures.Select((texture, index) => (Texture: texture, Index: index))
                .Where(item => item.Texture.Pixels != null)
                .Select(item => new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = item.Texture.Checksum,
                    Width = item.Texture.Width,
                    Height = item.Texture.Height,
                    PaletteType = formatLabel,
                    Index = item.Index,
                    ResolvedName = item.Texture.Name ?? QbKey.TryResolve(item.Texture.Checksum)
                })
                .ToList()
            : [];
    }

    private static List<PsxTextureEntry> BuildNextGenEntries(
        AssetSource source,
        byte[] data,
        PsxFileEntry parent)
    {
        var result = TextureSourceDecoding.ParseNextGenTextures(source, data);
        return result.Success
            ? result.Textures.Select((texture, index) => (Texture: texture, Index: index))
                .Where(item => item.Texture.Pixels != null)
                .Select(item => new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = item.Texture.Checksum,
                    Width = item.Texture.Width,
                    Height = item.Texture.Height,
                    PaletteType = DescribeNextGenFormat(item.Texture.Psm),
                    Index = item.Index,
                    ResolvedName = item.Texture.Name ?? QbKey.TryResolve(item.Texture.Checksum)
                })
                .ToList()
            : [];
    }

    private static List<PsxTextureEntry> BuildPs3ImgEntries(
        AssetSource source,
        byte[] data,
        PsxFileEntry parent)
    {
        var result = Ps3ImgFile.Parse(source, data);
        return result.Success
            ? result.Textures.Select((texture, index) => (Texture: texture, Index: index))
                .Where(item => item.Texture.Pixels != null)
                .Select(item => new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = item.Texture.Checksum,
                    Width = item.Texture.Width,
                    Height = item.Texture.Height,
                    PaletteType = DescribeNextGenFormat(item.Texture.Psm),
                    Index = item.Index,
                    ResolvedName = TextureSourceDecoding.StripCompoundExtension(parent.FileName)
                })
                .ToList()
            : [];
    }

    /// <summary>Keeps legacy byte-based discovery on the same original base decoder and child-row construction.</summary>
    /// <param name="data">The existing complete encoded input, borrowed unchanged.</param>
    /// <param name="parent">The exact parent retained by the legacy listing or expansion caller.</param>
    /// <returns>The original single child or unavailable empty list.</returns>
    private static List<PsxTextureEntry> BuildPvrEntries(byte[] data, PsxFileEntry parent) =>
        BuildPvrEntries(PvrFileDecoder.DecodeToRgba(data), parent);

    /// <summary>Builds the original standalone child row from an already decoded base without changing its identity.</summary>
    /// <param name="pvr">The original base decode, or null for the existing unavailable result.</param>
    /// <param name="parent">The same retained parent used by checks, focus and source navigation.</param>
    /// <returns>One original ordinal-zero row with the existing name and dimensions, or an empty list.</returns>
    private static List<PsxTextureEntry> BuildPvrEntries((byte[] Rgba, int Width, int Height)? pvr, PsxFileEntry parent)
    {
        return pvr != null
            ?
            [
                new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = 0,
                    Width = pvr.Value.Width,
                    Height = pvr.Value.Height,
                    PaletteType = "PVR",
                    Index = 0,
                    ResolvedName = Path.GetFileNameWithoutExtension(parent.FileName)
                }
            ]
            : [];
    }

    /// <summary>
    ///     N64 records hold exactly one texture; the embedded name (dictionary
    ///     records) beats the file stem, and psxtxt_&lt;id&gt; names carry the PS1
    ///     cross-platform texture id.
    /// </summary>
    /// <summary>
    ///     One row per bank record. The pixels are a sibling container entry, so a
    ///     record whose blob is missing is dropped rather than shown as a broken row —
    ///     which is also the gate that keeps a look-alike out (see NdsTextureCompanions).
    /// </summary>
    private static List<PsxTextureEntry> BuildNdsEntries(
        AssetSource source, byte[] data, PsxFileEntry parent)
    {
        if (!NdsTextureCompanions.TryParseBank(source, data, out var bank, out _))
        {
            return [];
        }

        var rows = new List<PsxTextureEntry>(bank.Count);
        for (var i = 0; i < bank.Count; i++)
        {
            var record = bank[i];
            rows.Add(new PsxTextureEntry
            {
                Parent = parent,
                NameHash = record.PixelId,
                Width = record.Width,
                Height = record.Height,
                PaletteType = $"DS {record.Format}",
                Index = i,
                ResolvedName = $"{i:D3}_{record.PixelId:x8}"
            });
        }

        return rows;
    }

    private static List<PsxTextureEntry> BuildN64Entries(byte[] data, PsxFileEntry parent)
    {
        var texture = TextureSourceDecoding.TryDecodeN64(data);
        return texture != null
            ?
            [
                new PsxTextureEntry
                {
                    Parent = parent,
                    NameHash = 0,
                    Width = texture.Width,
                    Height = texture.Height,
                    PaletteType = $"N64 {texture.Format}",
                    Index = 0,
                    ResolvedName = texture.Name ?? TextureSourceDecoding.StripCompoundExtension(parent.FileName)
                }
            ]
            : [];
    }

    private static List<PsxTextureEntry> BuildFntEntries(byte[] data, PsxFileEntry parent)
    {
        var font = TextureSourceDecoding.TryParseFnt(data, parent.FileName);
        if (font == null)
        {
            return [];
        }

        var paletteType = font.IndexedAtlas is not null ? "8bpp CLUT"
            : font.HasPalette ? "4bpp CLUT" : "4bpp unpaletted";
        return font.Glyphs
            .Select(glyph => new PsxTextureEntry
            {
                Parent = parent,
                NameHash = 0,
                Width = glyph.Width,
                Height = glyph.Height,
                PaletteType = paletteType,
                Index = glyph.Index,
                ResolvedName = glyph.SourceCode is { } code
                    ? $"glyph {glyph.Index:D3} · code {code}"
                    : $"glyph {glyph.Index:D3}"
            })
            .ToList();
    }

    private static List<PsxTextureEntry> BuildGbcImageEntries(GbcTextureCatalog catalog, PsxFileEntry parent)
    {
        return catalog.Entries.Select(image => new PsxTextureEntry
        {
            Parent = parent,
            NameHash = 0,
            Width = image.Width,
            Height = image.Height,
            Index = image.Index,
            PaletteType = catalog.TitleLabel + ((image.Kind, image.ClothingIndex) switch
            {
                ("sprite", { } clothing) => $" GBC sprite · appearance {clothing} · RGB555",
                ("sprite", _) => " GBC sprite · source group palette · RGB555",
                ("font", _) => $" GBC font · sheet {image.FontSheetIndex} · style {image.PaletteStyleIndex} · RGB555",
                _ => " GBC background · RGB555"
            }),
            ResolvedName = image.Name,
            ImageKind = image.Kind,
            SourceContextIndex = image.ContextIndex,
            SourceFrameIndex = image.SourceFrameIndex,
            SourceClothingIndex = image.ClothingIndex,
            FontSheetIndex = image.FontSheetIndex,
            PaletteStyleIndex = image.PaletteStyleIndex,
            PixelOriginOffsetX = image.PixelOriginOffsetX,
            PixelOriginOffsetY = image.PixelOriginOffsetY,
            ObjectAnchorX = image.ObjectAnchorX,
            ObjectAnchorY = image.ObjectAnchorY,
            CoordinatePolicy = image.CoordinatePolicy
        }).ToList();
    }

    private static List<PsxTextureEntry> BuildGbaEntries(byte[] data, PsxFileEntry parent)
    {
        return GbaScreenArt.Read(data)
            .Select((image, index) => new PsxTextureEntry
            {
                Parent = parent,
                NameHash = 0,
                Width = image.Width,
                Height = image.Height,
                PaletteType = "GBA 8bpp",
                Index = index,
                ResolvedName = image.Name
            })
            .ToList();
    }

    private static List<PsxTextureEntry> BuildPsxEntries(byte[] data, PsxFileEntry parent)
    {
        return PsxLibrary.EnumerateTextures(data)
            .Select((texture, index) => new PsxTextureEntry
            {
                Parent = parent,
                NameHash = texture.NameHash,
                Width = texture.Header.Width,
                Height = texture.Header.Height,
                PaletteType = PsxLibrary.DescribePaletteType(texture.Header),
                Index = index,
                ResolvedName = QbKey.TryResolve(texture.NameHash)
            })
            .ToList();
    }

    private static (byte[] rgba, int width, int height)? GetPreviewTexture(Ps2TexResult result, int textureIndex)
    {
        return TexturePreviewSelector.Select(result, textureIndex);
    }

    private static string DescribeNextGenFormat(uint format)
    {
        return format switch
        {
            0x06 => "Xbox 360 ARGB8888",
            0x12 => "Xbox 360 DXT1",
            0x14 => "Xbox 360 DXT5",
            0x31 => "Xbox 360 DXN / BC5",
            0x85 => "PS3 ARGB8888",
            0x86 => "PS3 DXT1",
            0x88 => "PS3 DXT5",
            0xA6 => "PS3 DXT1 (linear)",
            0xA8 => "PS3 DXT5 (linear)",
            _ => $"Next-Gen TEX (0x{format:X2})"
        };
    }

}
