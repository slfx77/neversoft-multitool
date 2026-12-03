using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Font;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture.Gba;
using NeversoftMultitool.Core.Formats.Texture.N64;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Executes existing texture exporters through a portable contract without taking ownership of the input.</summary>
internal sealed class TextureExtractionOperation : IExecutableOperation<TextureExtractionRequest, TextureExtractionResult>
{
    /// <summary>Executes synchronously so existing callers retain their processing and reporting order.</summary>
    /// <param name="request">The captured options and borrowed input; the caller retains its owner through completion.</param>
    /// <param name="cancellationToken">Cancels admission and the format branches that already support cancellation.</param>
    /// <returns>The existing format counters, skip/success state and applicable failure message.</returns>
    public Task<TextureExtractionResult> ExecuteAsync(TextureExtractionRequest request, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Execute(request, cancellationToken));
    }

    /// <summary>Dispatches the original source and options to the existing format-specific exporters.</summary>
    /// <param name="entry">The captured input, source policy and output options.</param>
    /// <param name="cancellationToken">Cancels admission and the existing cancellable format branches.</param>
    /// <returns>The existing output accounting. PSX, NGC and Xbox-family reader failures retain their message; other thrown failures propagate.</returns>
    /// <exception cref="ArgumentException">The file-stream policy is not for a loose PSX file, the Xbox family has no loose file source,
    /// or an explicit NGC/Xbox-family output stem is unsafe or belongs to another format.</exception>
    internal static TextureExtractionResult Execute(TextureExtractionRequest entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        if (entry.OutputStem is { } outputStem &&
            (entry.Format is not (TextureFileFormat.NgcTex or TextureFileFormat.XbxTextureFamily) || string.IsNullOrWhiteSpace(outputStem) ||
             outputStem is "." or ".." || Path.IsPathRooted(outputStem) ||
             outputStem.Contains('/') || outputStem.Contains('\\')))
        {
            throw new ArgumentException(entry.Format == TextureFileFormat.XbxTextureFamily
                ? "An explicit Xbox texture-family output stem must be a single relative filename component."
                : "An explicit NGC output stem must be a single relative filename component.", nameof(entry));
        }
        if (entry.UseFileStream)
        {
            if (entry.Format != TextureFileFormat.Psx || entry.Source is not FileSystemAssetSource fileSource)
            {
                throw new ArgumentException("File-stream extraction requires a loose PSX source.", nameof(entry));
            }
            var streamed = PsxLibrary.ExtractTextures(fileSource.FileSystemPath, entry.OutputDirectory,
                entry.CreateSubdirectories, entry.WriteDds, entry.WriteMipAtlas);
            return new(streamed.TotalTextures, streamed.TexturesWritten, streamed.Skipped, streamed.Success,
                streamed.ErrorMessage);
        }
        var outputDir = entry.OutputDirectory;
        var createSubDirs = entry.CreateSubdirectories;
        var writeDds = entry.WriteDds;
        var writeMipAtlas = entry.WriteMipAtlas;
        if (entry.Format == TextureFileFormat.XbxTextureFamily)
        {
            return ExtractXbxTextureFamily(entry);
        }
        if (entry.Format == TextureFileFormat.Thps4J2MeSprites)
            return Thps4J2MeTextureSet.Export(entry, cancellationToken);
        if (entry.Format == TextureFileFormat.GbcImages)
        {
            return ExtractGbcImages(entry, GbcTextureSourceCache.Get(entry.Source, cancellationToken), outputDir,
                createSubDirs, cancellationToken);
        }

        var stem = entry.OutputStem ?? TextureSourceDecoding.StripCompoundExtension(entry.FileName);
        if (entry.Format == TextureFileFormat.Pvr)
        {
            return ExtractPvr(entry.Source, outputDir, stem, createSubDirs, cancellationToken);
        }
        if (entry.Format == TextureFileFormat.StandardImage)
        {
            return ExtractStandardImage(entry, outputDir, createSubDirs, cancellationToken);
        }
        var data = entry.Source.ReadBytes();

        return entry.Format switch
        {
            TextureFileFormat.InfospaceImages => ExtractInfospaceImages(entry, data, outputDir, createSubDirs),
            TextureFileFormat.Ps2Tex => ExtractPs2Textures(data, outputDir, stem),
            TextureFileFormat.NgcTex => ExtractNgcTextures(data, outputDir, stem),
            TextureFileFormat.NextGenTex =>
                ExtractNextGenTextures(entry.Source, data, outputDir, stem),
            TextureFileFormat.Ps3Img =>
                ExtractPs3Img(entry.Source, data, outputDir, stem, createSubDirs),
            TextureFileFormat.XbxTex => ExtractXbxTextures(data, outputDir, stem, entry),
            TextureFileFormat.XbxImg or TextureFileFormat.Thps4PcDatImg =>
                ExtractXbxImage(data, outputDir, stem, createSubDirs, entry),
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

    /// <summary>Exports Infospace records and their manifest, preserving relative directories and existing-file skips.</summary>
    /// <param name="entry">The captured immutable input plan and borrowed source.</param>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractInfospaceImages(
        TextureExtractionRequest entry, byte[] data, string outputDir, bool createSubDirs)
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

            TransactionalOutputFile.WriteTransactionally(path, [entry.Source.FileSystemPath], temporary =>
                ImageWriter.WritePng(temporary, record.Width, record.Height, record.Pixels));
            written++;
        }

        var manifestPath = Path.Combine(directory, "images.json");
        if (!File.Exists(manifestPath))
        {
            TransactionalOutputFile.WriteAllTextTransactionally(manifestPath,
                InfospaceImageBank.CreateManifest(relative, data, records), [entry.Source.FileSystemPath]);
        }

        return new(records.Count, written, written == 0, true);
    }

    /// <summary>Exports one standard image while preserving source aliases and existing outputs.</summary>
    /// <param name="entry">The captured immutable input plan and borrowed source.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <param name="cancellationToken">Cancels source preparation and decoding before output publication.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractStandardImage(
        TextureExtractionRequest entry, string outputDir, bool createSubDirs, CancellationToken cancellationToken)
    {
        var result = TextureSourceDecoding.ParseStandardImage(entry.Source, cancellationToken);
        if (!result.Success)
        {
            return new(0, 0, false, false);
        }

        var path = StandardImagePaths.GetOutputPath(outputDir,
            string.IsNullOrEmpty(entry.RelativePath) ? entry.FileName : entry.RelativePath, createSubDirs);
        // Existing source images and prior exports must never be silently replaced.
        if (File.Exists(path))
        {
            return new(1, 0, true, true);
        }

        var texture = result.Textures[0];
        TransactionalOutputFile.WriteTransactionally(path, [entry.Source.FileSystemPath], temporary =>
            ImageWriter.WritePng(temporary, texture.Width, texture.Height, texture.Pixels!),
            cancellationToken: cancellationToken);
        return new(1, 1, false, true);
    }

    /// <summary>Resolves DS bank companions through the original source and preserves per-record output names.</summary>
    /// <param name="source">The original borrowed source for companion lookup.</param>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractNdsTextures(
        AssetSource source, byte[] data, string outputDir, string stem)
    {
        if (!NdsTextureCompanions.TryParseBank(source, data, out var bank, out var texels))
        {
            return new(0, 0, false, false);
        }

        Directory.CreateDirectory(outputDir);
        var result = NdsTextureOutput.WritePngs(bank, texels, outputDir, stem);
        return new(bank.Count, result.Written, false, result.Written > 0);
    }

    /// <summary>Exports the existing font atlas and metrics manifest together.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="sourceFile">The original source name recorded in the manifest.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractFnt(
        byte[] data,
        string outputDir,
        string stem,
        string sourceFile,
        bool createSubDirs)
    {
        var font = TextureSourceDecoding.TryParseFnt(data);
        if (font == null)
        {
            return new(0, 0, false, false);
        }

        // Honor the per-file subdirectory option the same way the single-texture formats do,
        // keeping the atlas and its manifest together.
        var directory = createSubDirs ? Path.Combine(outputDir, stem) : outputDir;
        FntOutput.Write(directory, stem, sourceFile, font);
        return new(font.Glyphs.Length, font.Glyphs.Length, false, true);
    }

    /// <summary>Validates the retained GBC source and exports its established appearance catalog.</summary>
    /// <param name="entry">The captured immutable input plan and borrowed source.</param>
    /// <param name="catalog">The catalog prepared from the same source.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <param name="token">Cancels supported source validation and export work.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractGbcImages(
        TextureExtractionRequest entry, GbcTextureCatalog catalog, string outputDir, bool createSubDirs, CancellationToken token)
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
            var current = GbcTextureSourceCache.ReadCartridge(entry.Source, token);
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
        return new(catalog.Entries.Count, written, false, true);
    }

    /// <summary>Exports decoded PS2 textures with their established names and counts.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractPs2Textures(
        byte[] data,
        string outputDir,
        string stem)
    {
        var result = Ps2TextureParser.Parse(data);
        if (!result.Success)
        {
            return new(0, 0, false, false);
        }

        var written = Ps2TexFile.SaveAllAsPng(result, outputDir, stem);
        return new(result.Textures.Count, written, false, true);
    }

    /// <summary>Exports decoded GameCube textures with their established names and counts.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractNgcTextures(
        byte[] data,
        string outputDir,
        string stem)
    {
        var result = NgcTexFile.Parse(data);
        if (!result.Success)
        {
            return new(0, 0, false, false, result.ErrorMessage);
        }

        var written = NgcTexFile.SaveAllAsPng(result, outputDir, stem);
        return new(result.Textures.Count, written, false, true);
    }

    /// <summary>Exports the loose Xbox texture family through its original filename-directed readers and output writers.</summary>
    /// <param name="entry">The original loose-file source, filename and planned output options; dictionaries retain their established directory layout.</param>
    /// <returns>The original logical-texture and PNG counts, parser diagnostic, or explicit nonempty zero-decodable failure.</returns>
    /// <exception cref="ArgumentException">The source is not a loose filesystem input.</exception>
    /// <remarks>Empty parsed inputs remain successful even for the image branch. No cancellation checks interrupt admitted
    /// parsing or writing; the caller's existing operation admission controls cancellation. Writer exceptions propagate unchanged.</remarks>
    private static TextureExtractionResult ExtractXbxTextureFamily(TextureExtractionRequest entry)
    {
        if (entry.Source is not FileSystemAssetSource familySource)
        {
            throw new ArgumentException("Xbox texture-family extraction requires a loose file source.", nameof(entry));
        }
        var stem = entry.OutputStem ?? TextureSourceDecoding.GetXbxFamilyOutputStem(entry.FileName);
        var result = TextureSourceDecoding.ParseXbxTextureFamily(familySource.FileSystemPath, entry.FileName);
        if (!result.Success)
        {
            return new(0, 0, false, false, result.ErrorMessage);
        }
        var written = TextureSourceDecoding.IsXbxFamilyImage(entry.FileName)
            ? XbxImgFile.SaveAsPng(result, BuildSingleTextureOutputPath(entry.OutputDirectory, stem, entry.CreateSubdirectories))
            : XbxTexFile.SaveAllAsPng(result, entry.OutputDirectory, stem);
        var hasNoDecodableTextures = result.Textures.Count > 0 && written == 0;
        return new(result.Textures.Count, written, false, !hasNoDecodableTextures,
            hasNoDecodableTextures ? "No decodable textures" : null);
    }

    /// <summary>Exports decoded Xbox or THAW texture dictionaries using their existing routing.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="entry">The original format and source name used to select the dictionary decoder.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractXbxTextures(
        byte[] data,
        string outputDir,
        string stem,
        TextureExtractionRequest entry)
    {
        var result = TextureSourceDecoding.ParseXbxTextures(data, entry.Format, entry.Source.EntryName);
        if (!result.Success)
        {
            return new(0, 0, false, false);
        }

        var written = XbxTexFile.SaveAllAsPng(result, outputDir, stem);
        return new(result.Textures.Count, written, false, true);
    }

    /// <summary>Exports the existing Xbox 360 or PS3 dictionary and companion interpretation.</summary>
    /// <param name="source">The original borrowed source for companion lookup.</param>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractNextGenTextures(
        AssetSource source,
        byte[] data,
        string outputDir,
        string stem)
    {
        var result = TextureSourceDecoding.ParseNextGenTextures(source, data);
        if (!result.Success)
        {
            return new(0, 0, false, false);
        }

        var written = XbxTexFile.SaveAllAsPng(result, outputDir, stem);
        return new(result.Textures.Count, written, false, true);
    }

    /// <summary>Exports one PS3 image with its original source companion and directory policy.</summary>
    /// <param name="source">The original borrowed source for companion lookup.</param>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractPs3Img(
        AssetSource source,
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs)
    {
        var result = Ps3ImgFile.Parse(source, data);
        if (!result.Success)
        {
            return new(0, 0, false, false);
        }

        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        var written = XbxImgFile.SaveAsPng(result, outPath);
        return new(1, written, false, written == 1);
    }

    /// <summary>Exports one Xbox, THAW or THPS4 PC image with its existing directory policy.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <param name="entry">The original format and source name used to select the image decoder.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractXbxImage(
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs,
        TextureExtractionRequest entry)
    {
        var result = TextureSourceDecoding.ParseXbxTextures(data, entry.Format, entry.Source.EntryName);
        if (!result.Success)
        {
            return new(0, 0, false, false);
        }

        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        var written = XbxImgFile.SaveAsPng(result, outPath);
        return new(1, written, false, true);
    }

    /// <summary>Exports one PowerVR image using the existing decoder and output layout.</summary>
    /// <param name="source">The original source retained by the caller until any failed cleanup retires.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <param name="cancellationToken">Cancels source preparation and decoding before PNG output begins.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractPvr(
        AssetSource source,
        string outputDir,
        string stem,
        bool createSubDirs, CancellationToken cancellationToken)
    {
        // Retire encoded input before output-directory creation or publication, as the original ReadBytes preflight did.
        var decoded = PvrFileDecoder.DecodeToRgba(source, cancellationToken);
        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        if (decoded is not { } image)
        {
            return new(1, 0, false, false);
        }
        ImageWriter.WritePng(outPath, image.Width, image.Height, image.Rgba);
        return new(1, 1, false, true);
    }

    /// <summary>Exports an N64 texture and stored mip companions while counting one logical texture.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractN64Texture(
        byte[] data,
        string outputDir,
        string stem,
        bool createSubDirs)
    {
        var texture = TextureSourceDecoding.TryDecodeN64(data);
        if (texture == null)
        {
            return new(0, 0, false, false);
        }

        var outPath = BuildSingleTextureOutputPath(outputDir, stem, createSubDirs);
        // The row still represents one logical texture, so the extraction
        // count remains one. Stored lower-resolution levels are written as
        // deterministic _mipN companions beside the historical top-level PNG.
        N64TextureOutput.WritePngLevels(texture, outPath);
        return new(1, 1, false, true);
    }

    /// <summary>Exports recognized GBA screens beneath their established ROM directory.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractGbaImages(
        byte[] data,
        string outputDir,
        string stem)
    {
        var images = GbaRomImages.ScanFullScreenImages(data);
        if (images.Count == 0)
        {
            return new(0, 0, false, false);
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

        return new(images.Count, written, false, true);
    }

    /// <summary>Exports a borrowed PSX payload and retains its detailed failure message.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="label">The original source label.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <param name="writeDds">Whether PSX extraction includes DDS output.</param>
    /// <param name="writeMipAtlas">Whether PSX extraction includes its mip atlas.</param>
    /// <returns>The existing output counts and success/skip flags.</returns>
    private static TextureExtractionResult ExtractPsxTextures(
        byte[] data,
        string label,
        string outputDir,
        bool createSubDirs,
        bool writeDds,
        bool writeMipAtlas)
    {
        var result = PsxLibrary.ExtractTextures(data, label, outputDir, createSubDirs, writeDds, writeMipAtlas);
        return new(result.TotalTextures, result.TexturesWritten, result.Skipped, result.Success, result.ErrorMessage);
    }

    /// <summary>Creates the applicable per-input directory and returns the established image output path.</summary>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="stem">The established output stem.</param>
    /// <param name="createSubDirs">Whether to use the format's established per-input directory.</param>
    /// <returns>The established PNG destination after creating any requested per-input directory.</returns>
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
}
