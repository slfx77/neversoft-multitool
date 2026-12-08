using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Font;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture.Gba;
using NeversoftMultitool.Core.Formats.Texture.N64;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Shares the existing texture parsing and name interpretation between previews and portable exports.</summary>
internal static class TextureSourceDecoding
{
    private const string StandardImageRetirementKey = "StandardImageFile.SourceRetirement";
    private static readonly IReadOnlyList<IReadOnlyList<string>> InputRetirementStages =
    [
        ["PvrFileDecoder.InputRetirement"],
        ["PvrFileDecoder.SnapshotRetirement", "SeekableInputSnapshot.InputRetirement",
            "PreEntrySnapshot.EncodedInputRetirement", "PreEntrySnapshot.DecodedInputRetirement",
            StreamingMediaProcess.RetirementDataKey],
        [StandardImageRetirementKey]
    ];
    private static readonly IReadOnlyList<IReadOnlyList<string>> StandardImagePrerequisites =
        [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];

    /// <summary>Retains completed texture input failures before the original source lease.</summary>
    /// <param name="failure">The original failure graph, captured before cancellation or display normalization.</param>
    /// <returns>A cached ordered retry owner, or null when no known input remains pending.</returns>
    /// <remarks>Existing PVR stage order is preserved. Standard-image cursors retire after failed capture
    /// prerequisites. Lookup never releases resources; callers retain the owner until explicit retirement succeeds.</remarks>
    internal static IAsyncDisposable? GetInputRetirement(Exception failure) =>
        AssetInputRetirement.GetRetirement(failure, "TextureSourceDecoding.InputRetirement", InputRetirementStages, []);

    internal static bool IsSingleImageFileName(string path) =>
        StandardImageFile.IsCandidateFileName(path) || ParticleImageFile.IsCandidateFileName(path);

    internal static Ps2TexResult ParseSingleImageInput(Stream input, string path, CancellationToken cancellationToken) =>
        ParticleImageFile.IsCandidateFileName(path)
            ? ParticleImageFile.ParseInput(input, cancellationToken)
            : StandardImageFile.ParseInput(input, cancellationToken);

    /// <summary>Decodes one original image occurrence and retires its opened cursor before publishing pixels.</summary>
    /// <param name="source">The borrowed asset and source lease, retained by the caller through failed cleanup.</param>
    /// <param name="cancellationToken">Cancels opening, bounded capture, decoding and publication.</param>
    /// <returns>The strict PNG, BMP, static GIF or particle image result with independent decoded pixels.</returns>
    /// <exception cref="OperationCanceledException">The original request was canceled.</exception>
    /// <exception cref="IOException">Reading or cursor retirement fails; marked inputs remain retryable.</exception>
    /// <remarks>Only the opened cursor is owned here. Standard images can avoid a full encoded array; particle
    /// images use the existing byte-based texture readers. Legacy source adapters may buffer inside OpenRead.
    /// Original decode/read failures survive secondary cleanup failures, and failed cleanup is never retried here.</remarks>
    internal static Ps2TexResult ParseStandardImage(AssetSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        var owner = new MediaInputOwner(new ExploreArchiveOwner(input));
        Ps2TexResult result;
        try
        {
            result = ParseSingleImageInput(input, source.EntryName, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            var pending = AssetInputRetirement.GetRetirement(error, "StandardImageFile.PrerequisiteRetirement",
                StandardImagePrerequisites, []);
            if (pending is not null)
            {
                // A failed snapshot must settle before the original archive cursor or source is released.
                error.Data[StandardImageRetirementKey] = owner;
            }
            else
            {
                try { AssetInputRetirement.RetireOwner(owner); }
                catch (Exception cleanup)
                {
                    error.Data["StandardImageFile.InputCleanupFailure"] = cleanup;
                    error.Data[StandardImageRetirementKey] = owner;
                }
            }
            throw;
        }
        try { AssetInputRetirement.RetireOwner(owner); }
        catch (Exception error)
        {
            error.Data[StandardImageRetirementKey] = owner;
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static readonly string[] XbxFamilyImageSuffixes =
        [".img.xbx", ".img.wpc", ".img.xen", ".img.ps3", ".img.ngc", ".img"];

    /// <summary>Existing compound suffixes accepted by texture discovery and removed by output naming.</summary>
    internal static readonly string[] CompoundTextureExtensions =
    [
        ".tex.xbx", ".img.xbx", ".tex.wpc", ".img.wpc",
        ".tex.xen", ".stex.xen", ".img.xen", ".tex.ps3", ".stex.ps3", ".img.ps3", ".tex.dat",
        Thps4PcDatTextureFile.Suffix,
        ".tex.ps2", ".img.ps2", ".tex.stex.ngc", ".stex.ngc", ".tex.ngc", ".img.ngc", ".stex",
        ".tex.n64", ".tex.psp", ".img.psp"
    ];

    /// <summary>Counts the same supported decoded textures used by browsing without materializing streamed PVR or standard-image input.</summary>
    /// <param name="source">The original source, whose owner remains retained through decoding and cursor retirement.</param>
    /// <param name="format">The existing detected format; no new format inference or admission is introduced.</param>
    /// <param name="cancellationToken">Cancels before and after synchronous parsing and during supported streaming reads.</param>
    /// <returns>The original supported-texture count, including zero for a parser's recovered failure.</returns>
    /// <exception cref="OperationCanceledException">The source request was canceled before publication.</exception>
    /// <exception cref="IOException">Input reading or retirement fails; marked retirement must be retained by the caller.</exception>
    /// <remarks>PVR and standard images retain decoded RGBA allocations and their existing limits. Other formats keep
    /// their existing byte-based readers and GBC cache. This method neither normalizes exceptions nor takes source ownership.</remarks>
    internal static int CountTextures(AssetSource source, TextureFileFormat format,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        int count;
        if (format == TextureFileFormat.Thps4J2MeSprites)
        {
            count = Thps4J2MeTextureSet.Read(source, cancellationToken).Count;
        }
        else if (format == TextureFileFormat.GbcImages)
        {
            count = GbcTextureSourceCache.Get(source, cancellationToken).Entries.Count;
        }
        else if (format == TextureFileFormat.Pvr)
        {
            count = PvrFileDecoder.DecodeToRgba(source, cancellationToken) is not null ? 1 : 0;
        }
        else if (format == TextureFileFormat.StandardImage)
        {
            count = CountParsedTextures(ParseStandardImage(source, cancellationToken));
        }
        else
        {
            var data = source.ReadBytes();
            cancellationToken.ThrowIfCancellationRequested();
            count = format switch
            {
                TextureFileFormat.InfospaceImages => CountParsedTextures(InfospaceImageBank.Parse(data)),
                TextureFileFormat.Ps2Tex => CountParsedTextures(Ps2TextureParser.Parse(data)),
                TextureFileFormat.NgcTex => CountParsedTextures(NgcTexFile.Parse(data)),
                TextureFileFormat.NextGenTex => CountParsedTextures(ParseNextGenTextures(source, data)),
                TextureFileFormat.Ps3Img => CountParsedTextures(Ps3ImgFile.Parse(source, data)),
                TextureFileFormat.XbxTex or TextureFileFormat.XbxImg or TextureFileFormat.Thps4PcDatImg =>
                    CountParsedTextures(ParseXbxTextures(data, format, source.EntryName)),
                TextureFileFormat.N64Tex => N64TexFile.IsN64Texture(data) ? 1 : 0,
                TextureFileFormat.Fnt => FntFile.CountGlyphs(data, source.EntryName),
                TextureFileFormat.GbaImage => GbaRomImages.ScanFullScreenImages(data).Count,
                TextureFileFormat.NdsTextureBank =>
                    NdsTextureCompanions.TryParseBank(source, data, out var nds, out _, cancellationToken) ? nds.Count : 0,
                _ => PsxLibrary.EnumerateTextures(data).Count
            };
        }
        cancellationToken.ThrowIfCancellationRequested();
        return count;
    }

    /// <summary>Retains the established success and decoded-pixel admission for parsed texture dictionaries.</summary>
    /// <param name="result">The original parser result, including metadata-only rows.</param>
    /// <returns>Only textures with decoded pixels when the parser reports success.</returns>
    private static int CountParsedTextures(Ps2TexResult result) =>
        result.Success ? result.Textures.Count(static texture => texture.Pixels is not null) : 0;

    /// <summary>Returns the parsed font or null for an unsupported font payload.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="fileName">The source name, including its platform suffix if present.</param>
    /// <returns>The parsed font, or null when the parser rejects the payload.</returns>
    internal static FntFile? TryParseFnt(byte[] data, string fileName)
    {
        return FntFile.TryParse(data, fileName, out var font) ? font : null;
    }

    /// <summary>Returns a decoded N64 texture or null for unsupported or invalid texture data.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <returns>The texture and its stored levels, or null for unsupported or invalid data.</returns>
    internal static N64TexFile.N64Texture? TryDecodeN64(byte[] data)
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

    /// <summary>Parses the existing next-generation dictionary using the original companion source.</summary>
    /// <param name="source">The original borrowed source for companion lookup.</param>
    /// <param name="data">The original reader payload.</param>
    /// <returns>The decoded dictionary and its existing reader success or failure state.</returns>
    internal static Ps2TexResult ParseNextGenTextures(AssetSource source, byte[] data)
    {
        return NextGenTexFile.Parse(source, data);
    }

    /// <summary>Identifies the original Xbox-family loose-image branch without inspecting or opening its source.</summary>
    /// <param name="fileName">The original filename, including any compound suffix.</param>
    /// <returns>True for the original IMG suffixes or the delimiter-free THPS4 PC image spelling.</returns>
    /// <exception cref="ArgumentNullException">The filename is null.</exception>
    internal static bool IsXbxFamilyImage(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return Thps4PcDatImageFile.IsCandidateFileName(fileName) ||
               OrdinalFileName.HasAnySuffix(fileName, XbxFamilyImageSuffixes);
    }

    /// <summary>Preserves the loose Xbox-family command's original compound-extension output naming.</summary>
    /// <param name="fileName">The original input filename or path; only its final component contributes to the stem.</param>
    /// <returns>The delimiter-free Aspyr stem or the original final-extension stem with a trailing TEX/IMG component removed.</returns>
    /// <exception cref="ArgumentNullException">The filename is null.</exception>
    internal static string GetXbxFamilyOutputStem(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = Path.GetFileName(fileName);
        if (Thps4PcDatImageFile.IsCandidateFileName(name))
        {
            return name[..^Thps4PcDatImageFile.Suffix.Length];
        }
        if (Thps4PcDatTextureFile.IsCandidateFileName(name))
        {
            return name[..^Thps4PcDatTextureFile.Suffix.Length];
        }
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) ||
            stem.EndsWith(".img", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^4];
        }
        return stem;
    }

    /// <summary>Parses the original loose Xbox-family source through its filename-directed image or dictionary readers.</summary>
    /// <param name="file">The exact physical source path, retained for original reader I/O policy and VRAM companion lookup.</param>
    /// <param name="fileName">The original filename selecting the established strict routes and parser fallback order.</param>
    /// <returns>The original reader result, including empty dictionaries and the final parser's diagnostic.</returns>
    /// <exception cref="ArgumentNullException">The physical path or filename is null.</exception>
    /// <exception cref="IOException">The final next-generation read or its physical companion lookup throws.</exception>
    /// <exception cref="UnauthorizedAccessException">The final next-generation read or its companion lookup is denied.</exception>
    /// <remarks>The individual file-based parsers retain their existing recovered failures. This method adds no catch,
    /// source copy, cancellation check or change to the generic GUI texture reader policy.</remarks>
    internal static Ps2TexResult ParseXbxTextureFamily(string file, string fileName)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(fileName);
        return IsXbxFamilyImage(fileName)
            ? ParseXbxFamilyImage(file, fileName)
            : ParseXbxFamilyDictionary(file, fileName);
    }

    /// <summary>Retains strict Aspyr, Xenon and PS3 loose-image routes before the Xbox, THAW and GameCube fallback chain.</summary>
    /// <param name="file">The exact original physical path passed to every selected parser.</param>
    /// <param name="fileName">The original IMG filename; no content-based rerouting replaces a strict suffix.</param>
    /// <returns>The first successful fallback result or the unchanged final parser diagnostic.</returns>
    private static Ps2TexResult ParseXbxFamilyImage(string file, string fileName)
    {
        if (Thps4PcDatImageFile.IsCandidateFileName(fileName))
        {
            return Thps4PcDatImageFile.Parse(file);
        }
        if (OrdinalFileName.HasSuffix(fileName, ".img.xen"))
        {
            return XenImgFile.Parse(file);
        }
        if (OrdinalFileName.HasSuffix(fileName, ".img.ps3"))
        {
            return Ps3ImgFile.Parse(file);
        }
        var result = XbxImgFile.Parse(file);
        if (!result.Success)
        {
            result = ThawImgFile.Parse(file);
        }
        if (!result.Success)
        {
            result = NgcTexFile.Parse(file);
        }
        return result;
    }

    /// <summary>Retains strict Aspyr and next-generation DAT readers before the Xbox, THAW, GameCube and next-generation fallback chain.</summary>
    /// <param name="file">The exact original physical path, including its physical companion identity.</param>
    /// <param name="fileName">The original filename distinguishing delimiter-free Aspyr names from compound TEX.DAT names.</param>
    /// <returns>The first successful fallback result or the unchanged final next-generation diagnostic.</returns>
    /// <exception cref="IOException">The next-generation file or companion read throws instead of returning a parser result.</exception>
    /// <exception cref="UnauthorizedAccessException">The next-generation file or companion read is denied.</exception>
    private static Ps2TexResult ParseXbxFamilyDictionary(string file, string fileName)
    {
        if (Thps4PcDatTextureFile.IsCandidateFileName(fileName))
        {
            return Thps4PcDatTextureFile.Parse(file);
        }
        if (OrdinalFileName.HasSuffix(fileName, ".tex.dat"))
        {
            return ParseXbxFamilyNextGenTextures(file);
        }
        var result = XbxTexFile.Parse(file);
        if (!result.Success)
        {
            result = ThawTexFile.Parse(file);
        }
        if (!result.Success)
        {
            result = NgcTexFile.Parse(file);
        }
        if (!result.Success)
        {
            result = ParseXbxFamilyNextGenTextures(file);
        }
        return result;
    }

    /// <summary>Reads the original next-generation dictionary and resolves its physical VRAM twin with the existing file-based policy.</summary>
    /// <param name="file">The exact physical dictionary path used by the command's established resolver.</param>
    /// <returns>The complete decoded or metadata-only dictionary result with its original diagnostics.</returns>
    /// <exception cref="IOException">Reading the dictionary or resolving its companion throws.</exception>
    /// <exception cref="UnauthorizedAccessException">Reading the dictionary or resolving its companion is denied.</exception>
    private static Ps2TexResult ParseXbxFamilyNextGenTextures(string file)
    {
        var data = File.ReadAllBytes(file);
        return NextGenTexFile.Parse(data, NextGenVramTwinLocator.TryLoad(file, data));
    }

    /// <summary>Preserves Xbox, THAW and PS2 zone texture detection and the resulting format label.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="format">The original detected format.</param>
    /// <param name="entryName">The original loose or archive entry name that identifies Aspyr dictionaries.</param>
    /// <returns>The existing decoded texture result, including failures.</returns>
    internal static Ps2TexResult ParseXbxTextures(byte[] data, TextureFileFormat format, string entryName)
    {
        return ParseXbxTextures(data, format, entryName, out _);
    }

    /// <summary>Preserves Xbox, THAW and PS2 zone texture detection and the resulting format label.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="format">The original detected format.</param>
    /// <param name="entryName">The original loose or archive entry name that identifies Aspyr dictionaries.</param>
    /// <param name="formatLabel">Receives the existing detected format description.</param>
    /// <returns>The existing decoded texture result, including failures.</returns>
    internal static Ps2TexResult ParseXbxTextures(
        byte[] data,
        TextureFileFormat format,
        string entryName,
        out string formatLabel)
    {
        if (format == TextureFileFormat.XbxTex && Thps4PcDatTextureFile.IsCandidateFileName(entryName))
        {
            formatLabel = "THPS4 PC TEX";
            return Thps4PcDatTextureFile.Parse(data);
        }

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

    /// <summary>Removes the existing recognized compound texture suffix from an input name.</summary>
    /// <param name="filename">The original input name including compound suffixes.</param>
    /// <returns>The unchanged filename when no recognized suffix matches, or its output stem.</returns>
    internal static string StripCompoundExtension(string filename)
    {
        if (Thps4PcDatImageFile.IsCandidateFileName(filename))
        {
            return filename[..^Thps4PcDatImageFile.Suffix.Length];
        }

        return OrdinalFileName.StripCompoundSuffix(filename, CompoundTextureExtensions);
    }
}
