using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Font;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Texture.Gba;
using NeversoftMultitool.Core.Formats.Texture.N64;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool;

internal static class TextureTabTextureOperations
{
    // A DS texture bank is named by the loader's own template. Keying on the whole
    // suffix rather than the bare .bin every DS asset carries costs nothing: every
    // content-valid bank in all three carts has this name — 94/94, 46/46 and 77/77 —
    // so admitting bare .bin would add ~13,000 rejected rows per cart for no gain.
    private const string NdsTextureBankSuffix = ".textureinfo.bin";

    private static readonly string[] CompoundTextureExtensions =
    [
        ".tex.xbx", ".img.xbx", ".tex.wpc", ".img.wpc",
        ".tex.xen", ".stex.xen", ".img.xen", ".tex.ps3", ".stex.ps3", ".img.ps3", ".tex.dat",
        Thps4PcDatTextureFile.Suffix,
        ".tex.ps2", ".img.ps2", ".tex.stex.ngc", ".stex.ngc", ".tex.ngc", ".img.ngc", ".stex",
        ".tex.n64", ".tex.psp", ".img.psp"
    ];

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
        if (InfospaceImageBank.IsCandidateFileName(name))
        {
            return true;
        }

        if (StandardImageFile.IsCandidateFileName(name))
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
               || ext.Equals(".fnt", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".gba", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".gbc", StringComparison.OrdinalIgnoreCase);
    }

    public static TextureFileFormat ClassifyFormat(string fileName)
    {
        if (InfospaceImageBank.IsCandidateFileName(fileName))
        {
            return TextureFileFormat.InfospaceImages;
        }

        if (StandardImageFile.IsCandidateFileName(fileName))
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
        // Must precede the PSX fallthrough below, which would otherwise claim .fnt.
        if (OrdinalFileName.HasSuffix(fileName, ".fnt"))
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

    public static int CountTextures(AssetSource source, TextureFileFormat format)
    {
        if (format == TextureFileFormat.GbcImages)
        {
            return GbcTextureSourceCache.Get(source).Entries.Count;
        }

        var data = source.ReadBytes();
        return format switch
        {
            TextureFileFormat.StandardImage => CountParsedTextures(StandardImageFile.Parse(data)),
            TextureFileFormat.InfospaceImages => CountParsedTextures(InfospaceImageBank.Parse(data)),
            TextureFileFormat.Ps2Tex => CountParsedTextures(Ps2TextureParser.Parse(data)),
            TextureFileFormat.NgcTex => CountParsedTextures(NgcTexFile.Parse(data)),
            TextureFileFormat.NextGenTex => CountParsedTextures(ParseNextGenTextures(source, data)),
            TextureFileFormat.Ps3Img => CountParsedTextures(Ps3ImgFile.Parse(source, data)),
            TextureFileFormat.XbxTex => CountParsedTextures(ParseXbxTextures(data, format)),
            TextureFileFormat.XbxImg => CountParsedTextures(ParseXbxTextures(data, format)),
            TextureFileFormat.Thps4PcDatImg => CountParsedTextures(ParseXbxTextures(data, format)),
            TextureFileFormat.Pvr => PvrFileDecoder.DecodeToRgba(data) != null ? 1 : 0,
            TextureFileFormat.N64Tex => N64TexFile.IsN64Texture(data) ? 1 : 0,
            TextureFileFormat.Fnt => TryParseFnt(data)?.Glyphs.Length ?? 0,
            TextureFileFormat.GbaImage => GbaRomImages.ScanFullScreenImages(data).Count,
            TextureFileFormat.NdsTextureBank =>
                NdsTextureCompanions.TryParseBank(source, data, out var nds, out _) ? nds.Count : 0,
            _ => PsxLibrary.EnumerateTextures(data).Count
        };
    }

    public static List<PsxTextureEntry> EnumerateChildren(PsxFileEntry parent)
    {
        var source = parent.Source;
        if (parent.Format == TextureFileFormat.GbcImages)
        {
            return BuildGbcImageEntries(GbcTextureSourceCache.Get(source), parent);
        }

        var data = source.ReadBytes();
        return parent.Format switch
        {
            TextureFileFormat.StandardImage => BuildStandardImageEntries(data, parent),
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

    public static (int totalTex, int writtenTex, bool skipped, bool success) ExtractTextures(
        PsxFileEntry entry,
        string outputDir,
        bool createSubDirs,
        bool writeDds,
        bool writeMipAtlas,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entry.Format == TextureFileFormat.GbcImages)
        {
            return ExtractGbcImages(entry, GbcTextureSourceCache.Get(entry.Source, cancellationToken), outputDir,
                createSubDirs, cancellationToken);
        }

        var stem = StripCompoundExtension(entry.FileName);
        var data = entry.Source.ReadBytes();

        return entry.Format switch
        {
            TextureFileFormat.StandardImage => ExtractStandardImage(entry, data, outputDir, createSubDirs),
            TextureFileFormat.InfospaceImages => ExtractInfospaceImages(entry, data, outputDir, createSubDirs),
            TextureFileFormat.Ps2Tex => ExtractPs2Textures(data, outputDir, stem),
            TextureFileFormat.NgcTex => ExtractNgcTextures(data, outputDir, stem),
            TextureFileFormat.NextGenTex =>
                ExtractNextGenTextures(entry.Source, data, outputDir, stem),
            TextureFileFormat.Ps3Img =>
                ExtractPs3Img(entry.Source, data, outputDir, stem, createSubDirs),
            TextureFileFormat.XbxTex => ExtractXbxTextures(data, outputDir, stem, entry.Format),
            TextureFileFormat.XbxImg => ExtractXbxImage(data, outputDir, stem, createSubDirs, entry.Format),
            TextureFileFormat.Thps4PcDatImg =>
                ExtractXbxImage(data, outputDir, stem, createSubDirs, entry.Format),
            TextureFileFormat.Pvr => ExtractPvr(data, outputDir, stem, createSubDirs),
            TextureFileFormat.N64Tex => ExtractN64Texture(data, outputDir, stem, createSubDirs),
            TextureFileFormat.GbaImage => ExtractGbaImages(data, outputDir, stem),
            TextureFileFormat.NdsTextureBank =>
                ExtractNdsTextures(entry.Source, data, outputDir, stem),
            // A font is one packed atlas plus one metrics manifest rather than a PNG per glyph,
            // and .fnt is a simple extension the compound-suffix stripper leaves intact.
            TextureFileFormat.Fnt => ExtractFnt(
                data,
                outputDir,
                Path.GetFileNameWithoutExtension(entry.FileName),
                entry.FileName,
                createSubDirs),
            _ => ExtractPsxTextures(data, entry.FileName, outputDir, createSubDirs, writeDds, writeMipAtlas)
        };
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
        if (format == TextureFileFormat.GbcImages)
        {
            var catalog = GbcTextureSourceCache.Get(source, token);
            if ((uint)textureIndex >= catalog.Entries.Count)
            {
                return null;
            }

            using var image = catalog.Render(textureIndex, token);
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);
            return (pixels, image.Width, image.Height);
        }

        var data = source.ReadBytes();
        switch (format)
        {
            case TextureFileFormat.StandardImage:
                return GetPreviewTexture(StandardImageFile.Parse(data), textureIndex);
            case TextureFileFormat.InfospaceImages:
                return GetPreviewTexture(InfospaceImageBank.Parse(data), textureIndex);
            case TextureFileFormat.Ps2Tex:
                return GetPreviewTexture(Ps2TextureParser.Parse(data), textureIndex);
            case TextureFileFormat.NgcTex:
                return GetPreviewTexture(NgcTexFile.Parse(data), textureIndex);
            case TextureFileFormat.NextGenTex:
                return GetPreviewTexture(ParseNextGenTextures(source, data), textureIndex);
            case TextureFileFormat.Ps3Img:
                return GetPreviewTexture(Ps3ImgFile.Parse(source, data), textureIndex);
            case TextureFileFormat.XbxTex:
                return GetPreviewTexture(ParseXbxTextures(data, format), textureIndex);
            case TextureFileFormat.XbxImg:
                return GetPreviewTexture(ParseXbxTextures(data, format), textureIndex);
            case TextureFileFormat.Thps4PcDatImg:
                return GetPreviewTexture(ParseXbxTextures(data, format), textureIndex);
            case TextureFileFormat.Pvr:
                return textureIndex == 0 ? PvrFileDecoder.DecodeToRgba(data) : null;
            case TextureFileFormat.N64Tex:
                {
                    if (textureIndex != 0)
                    {
                        return null;
                    }

                    var texture = TryDecodeN64(data);
                    // A record remains one selectable texture. Preview its
                    // authored level zero; extraction writes any stored mips.
                    return texture != null ? (texture.Rgba, texture.Width, texture.Height) : null;
                }
            case TextureFileFormat.NdsTextureBank:
                {
                    if (!NdsTextureCompanions.TryParseBank(source, data, out var bank, out var texels)
                        || textureIndex < 0 || textureIndex >= bank.Count)
                    {
                        return null;
                    }

                    var record = bank[textureIndex];
                    var pixels = texels(record.PixelId);
                    return pixels == null
                        ? null
                        : (NdsTextureDecoder.Decode(record, pixels), record.Width, record.Height);
                }
            case TextureFileFormat.Fnt:
                {
                    var font = TryParseFnt(data);
                    if (font == null || textureIndex < 0 || textureIndex >= font.Glyphs.Length)
                    {
                        return null;
                    }

                    var glyph = font.Glyphs[textureIndex];
                    return (FntAtlasBuilder.RenderGlyph(font, glyph), glyph.Width, glyph.Height);
                }
            case TextureFileFormat.GbaImage:
                {
                    var images = GbaRomImages.ScanFullScreenImages(data);
                    if (textureIndex < 0 || textureIndex >= images.Count)
                    {
                        return null;
                    }

                    return (images[textureIndex].Rgba, GbaRomImages.ScreenWidth, GbaRomImages.ScreenHeight);
                }
            default:
                return PsxLibrary.ExtractTextureAt(data, textureIndex, source.EntryName);
        }
    }

    private static int CountParsedTextures(Ps2TexResult result)
    {
        return result.Success ? result.Textures.Count(texture => texture.Pixels != null) : 0;
    }

    private static (int, int, bool, bool) ExtractInfospaceImages(
        PsxFileEntry entry, byte[] data, string outputDir, bool createSubDirs)
    {
        var records = InfospaceImageBank.Read(data);
        var relative = string.IsNullOrEmpty(entry.RelativePath) ? entry.FileName : entry.RelativePath;
        var directory = InfospaceImageBank.GetOutputDirectory(outputDir, relative, createSubDirs);
        var written = 0;
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            var path = Path.Combine(directory, record.FileName(index));
            if (File.Exists(path))
            {
                continue;
            }

            CLI.SourceSafeOutputFile.WriteTransactionally(path, [entry.Source.FileSystemPath], temporary =>
                ImageWriter.WritePng(temporary, record.Width, record.Height, record.Pixels));
            written++;
        }

        var manifestPath = Path.Combine(directory, "images.json");
        if (!File.Exists(manifestPath))
        {
            CLI.SourceSafeOutputFile.WriteAllTextTransactionally(manifestPath,
                InfospaceImageBank.CreateManifest(relative, data, records), [entry.Source.FileSystemPath]);
        }

        return (records.Count, written, written == 0, true);
    }

    private static List<PsxTextureEntry> BuildStandardImageEntries(byte[] data, PsxFileEntry parent)
    {
        var result = StandardImageFile.Parse(data);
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

    private static (int, int, bool, bool) ExtractStandardImage(
        PsxFileEntry entry, byte[] data, string outputDir, bool createSubDirs)
    {
        var result = StandardImageFile.Parse(data);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var path = StandardImagePaths.GetOutputPath(outputDir,
            string.IsNullOrEmpty(entry.RelativePath) ? entry.FileName : entry.RelativePath, createSubDirs);
        // Existing source images and prior exports must never be silently replaced.
        if (File.Exists(path))
        {
            return (1, 0, true, true);
        }

        var texture = result.Textures[0];
        CLI.SourceSafeOutputFile.WriteTransactionally(path, [entry.Source.FileSystemPath], temporary =>
            ImageWriter.WritePng(temporary, texture.Width, texture.Height, texture.Pixels!));
        return (1, 1, false, true);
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
        var result = ParseXbxTextures(data, parent.Format, out var formatLabel);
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
        var result = ParseNextGenTextures(source, data);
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
                    ResolvedName = StripCompoundExtension(parent.FileName)
                })
                .ToList()
            : [];
    }

    private static List<PsxTextureEntry> BuildPvrEntries(byte[] data, PsxFileEntry parent)
    {
        var pvr = PvrFileDecoder.DecodeToRgba(data);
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

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractNdsTextures(
        AssetSource source, byte[] data, string outputDir, string stem)
    {
        if (!NdsTextureCompanions.TryParseBank(source, data, out var bank, out var texels))
        {
            return (0, 0, false, false);
        }

        Directory.CreateDirectory(outputDir);
        var written = 0;
        for (var i = 0; i < bank.Count; i++)
        {
            var record = bank[i];
            var pixels = texels(record.PixelId);
            if (pixels == null)
            {
                continue;
            }
            // Same names the nds-texture command writes, so both surfaces agree.
            var path = Path.Combine(outputDir, $"{stem}_{i:D3}_{record.PixelId:x8}.png");
            ImageWriter.WritePng(path, record.Width, record.Height,
                NdsTextureDecoder.Decode(record, pixels));
            written++;
        }

        return (bank.Count, written, false, written > 0);
    }

    private static List<PsxTextureEntry> BuildN64Entries(byte[] data, PsxFileEntry parent)
    {
        var texture = TryDecodeN64(data);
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
                    ResolvedName = texture.Name ?? StripCompoundExtension(parent.FileName)
                }
            ]
            : [];
    }

    private static List<PsxTextureEntry> BuildFntEntries(byte[] data, PsxFileEntry parent)
    {
        var font = TryParseFnt(data);
        if (font == null)
        {
            return [];
        }

        var paletteType = font.HasPalette ? "4bpp CLUT" : "4bpp unpaletted";
        return font.Glyphs
            .Select(glyph => new PsxTextureEntry
            {
                Parent = parent,
                NameHash = 0,
                Width = glyph.Width,
                Height = glyph.Height,
                PaletteType = paletteType,
                Index = glyph.Index,
                // Glyphs are addressed by index, never by character: Font::CharMap is runtime
                // state and its ordering differs between builds of the same game.
                ResolvedName = $"glyph {glyph.Index:D3}"
            })
            .ToList();
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractFnt(
        byte[] data,
        string outputDir,
        string stem,
        string sourceFile,
        bool createSubDirs)
    {
        var font = TryParseFnt(data);
        if (font == null)
        {
            return (0, 0, false, false);
        }

        // Honour the per-file subdirectory option the same way the single-texture formats do,
        // keeping the atlas and its manifest together.
        var directory = createSubDirs ? Path.Combine(outputDir, stem) : outputDir;
        FntOutput.Write(directory, stem, sourceFile, font);
        return (font.Glyphs.Length, font.Glyphs.Length, false, true);
    }

    private static FntFile? TryParseFnt(byte[] data)
    {
        return FntFile.TryParse(data, out var font) ? font : null;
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

    private static (int, int, bool, bool) ExtractGbcImages(
        PsxFileEntry entry, GbcTextureCatalog catalog, string outputDir, bool createSubDirs, CancellationToken token)
    {
        var relative = string.IsNullOrEmpty(entry.RelativePath) ? entry.FileName : entry.RelativePath;
        var directory = GbcTextureOutput.GetOutputDirectory(outputDir, relative, createSubDirs, catalog);
        var sourcePath = entry.Source.FileSystemPath ?? (entry.Source as ArchiveAssetSource)?.Backend.ArchivePath;
        using var heldSource = sourcePath == null
            ? null
            : new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (entry.Source.FileSystemPath != null && heldSource != null &&
            (heldSource.Length is not (1048576 or 2097152) ||
             Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(heldSource)) != catalog.RomSha256))
        {
            throw new InvalidDataException("GBC cartridge changed after the texture source was read");
        }

        if (entry.Source is ArchiveAssetSource)
        {
            var current = entry.Source.ReadBytes();
            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(current)) != catalog.RomSha256)
            {
                throw new InvalidDataException("Archived GBC cartridge changed after the texture source was read");
            }
        }

        var sources = new List<string?> { sourcePath };
        if (sourcePath != null)
        {
            long bytes = 0;
            foreach (var adjacent in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!))
            {
                token.ThrowIfCancellationRequested();
                bytes += new FileInfo(adjacent).Length;
                if (sources.Count >= 4096 || bytes > 128 * 1024 * 1024)
                {
                    throw new InvalidDataException("GBC adjacent source inventory exceeds its bound");
                }

                sources.Add(adjacent);
            }
        }

        var written = GbcTextureOutput.WritePngs(catalog, directory, sources, token);
        return (catalog.Entries.Count, written, false, true);
    }

    private static List<PsxTextureEntry> BuildGbaEntries(byte[] data, PsxFileEntry parent)
    {
        return GbaRomImages.ScanFullScreenImages(data)
            .Select((image, index) => new PsxTextureEntry
            {
                Parent = parent,
                NameHash = 0,
                Width = GbaRomImages.ScreenWidth,
                Height = GbaRomImages.ScreenHeight,
                PaletteType = $"GBA 8bpp {image.Layout}",
                Index = index,
                ResolvedName = image.Name
            })
            .ToList();
    }

    private static N64TexFile.N64Texture? TryDecodeN64(byte[] data)
    {
        try
        {
            return N64TexFile.IsN64Texture(data) ? N64TexFile.Decode(data) : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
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

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractPs2Textures(
        byte[] data,
        string outputDir,
        string stem)
    {
        var result = Ps2TextureParser.Parse(data);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var written = Ps2TexFile.SaveAllAsPng(result, outputDir, stem);
        return (result.Textures.Count, written, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractNgcTextures(
        byte[] data,
        string outputDir,
        string stem)
    {
        var result = NgcTexFile.Parse(data);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var written = NgcTexFile.SaveAllAsPng(result, outputDir, stem);
        return (result.Textures.Count, written, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractXbxTextures(
        byte[] data,
        string outputDir,
        string stem,
        TextureFileFormat format)
    {
        var result = ParseXbxTextures(data, format);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var written = XbxTexFile.SaveAllAsPng(result, outputDir, stem);
        return (result.Textures.Count, written, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractNextGenTextures(
        AssetSource source,
        byte[] data,
        string outputDir,
        string stem)
    {
        var result = ParseNextGenTextures(source, data);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var written = XbxTexFile.SaveAllAsPng(result, outputDir, stem);
        return (result.Textures.Count, written, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractPs3Img(
        AssetSource source,
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs)
    {
        var result = Ps3ImgFile.Parse(source, data);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        var written = XbxImgFile.SaveAsPng(result, outPath);
        return (1, written, false, written == 1);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractXbxImage(
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs,
        TextureFileFormat format)
    {
        var result = ParseXbxTextures(data, format);
        if (!result.Success)
        {
            return (0, 0, false, false);
        }

        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        var written = XbxImgFile.SaveAsPng(result, outPath);
        return (1, written, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractPvr(
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs)
    {
        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        var ok = PvrFileDecoder.DecodeToPng(data, outPath);
        return (1, ok ? 1 : 0, false, ok);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractN64Texture(
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs)
    {
        var texture = TryDecodeN64(data);
        if (texture == null)
        {
            return (0, 0, false, false);
        }

        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        // The row still represents one logical texture, so the extraction
        // count remains one. Stored lower-resolution levels are written as
        // deterministic _mipN companions beside the historical top-level PNG.
        N64TextureOutput.WritePngLevels(texture, outPath);
        return (1, 1, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractGbaImages(
        byte[] data,
        string outputDir,
        string stem)
    {
        var images = GbaRomImages.ScanFullScreenImages(data);
        if (images.Count == 0)
        {
            return (0, 0, false, false);
        }

        // A ROM yields many anonymous screens; group them under the ROM's own
        // folder so distinct carts extracted together never collide. (.gba is a
        // simple extension the compound-suffix stripper leaves on the stem.)
        var dir = Path.Combine(outputDir, Path.GetFileNameWithoutExtension(stem));
        Directory.CreateDirectory(dir);
        var written = 0;
        foreach (var image in images)
        {
            ImageWriter.WritePng(
                Path.Combine(dir, image.Name + ".png"),
                GbaRomImages.ScreenWidth, GbaRomImages.ScreenHeight, image.Rgba);
            written++;
        }

        return (images.Count, written, false, true);
    }

    private static (int totalTex, int writtenTex, bool skipped, bool success) ExtractPsxTextures(
        byte[] data,
        string label,
        string outputDir,
        bool createSubDirs,
        bool writeDds,
        bool writeMipAtlas)
    {
        var result = PsxLibrary.ExtractTextures(data, label, outputDir, createSubDirs, writeDds, writeMipAtlas);
        return (result.TotalTextures, result.TexturesWritten, result.Skipped, result.Success);
    }

    private static string BuildSingleTextureOutputPath(string outputDir, string stem, bool createSubDirs)
    {
        var outPath = createSubDirs
            ? Path.Combine(outputDir, stem, stem + ".png")
            : Path.Combine(outputDir, stem + ".png");

        if (createSubDirs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        }

        return outPath;
    }

    private static (byte[] rgba, int width, int height)? GetPreviewTexture(Ps2TexResult result, int textureIndex)
    {
        return TexturePreviewSelector.Select(result, textureIndex);
    }

    private static Ps2TexResult ParseNextGenTextures(AssetSource source, byte[] data)
    {
        return NextGenTexFile.Parse(source, data);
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

    private static Ps2TexResult ParseXbxTextures(byte[] data, TextureFileFormat format)
    {
        return ParseXbxTextures(data, format, out _);
    }

    private static Ps2TexResult ParseXbxTextures(
        byte[] data,
        TextureFileFormat format,
        out string formatLabel)
    {
        if (format == TextureFileFormat.Thps4PcDatImg)
        {
            formatLabel = "THPS4 PC IMG";
            return Thps4PcDatImageFile.Parse(data);
        }

        if (format == TextureFileFormat.XbxImg)
        {
            formatLabel = "Xbox 360 IMG";
            var xenResult = XenImgFile.Parse(data);
            if (xenResult.Success || XenImgFile.IsXenImg(data))
            {
                return xenResult;
            }

            formatLabel = "Xbox IMG";
            var result = XbxImgFile.Parse(data);
            if (result.Success)
            {
                return result;
            }

            formatLabel = "THAW PC IMG";
            return ThawImgFile.Parse(data);
        }

        formatLabel = "Xbox TEX";
        var texResult = XbxTexFile.Parse(data);
        if (texResult.Success)
        {
            return texResult;
        }

        var thawResult = ThawTexFile.Parse(data);
        if (thawResult.Success)
        {
            formatLabel = "THAW PC TEX";
            return thawResult;
        }

        // THAW PS2 .stex zone textures (per-file decode; the CLI merges VRAM
        // across a zone's files, but every texture also decodes standalone).
        if (ThawZoneTexFile.IsThawZoneTex(data))
        {
            var textures = ThawZoneTexFile.DecodeAllFromFile(data);
            if (textures.Count > 0)
            {
                formatLabel = "THAW Zone TEX (PS2)";
                return new Ps2TexResult(textures);
            }
        }

        return thawResult;
    }

    private static string StripCompoundExtension(string filename)
    {
        if (Thps4PcDatImageFile.IsCandidateFileName(filename))
        {
            return filename[..^Thps4PcDatImageFile.Suffix.Length];
        }

        return OrdinalFileName.StripCompoundSuffix(filename, CompoundTextureExtensions);
    }
}
