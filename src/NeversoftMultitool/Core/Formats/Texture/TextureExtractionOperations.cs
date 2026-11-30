using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Registers portable texture extraction around the existing handlers without owning sources or jobs.</summary>
internal static class TextureExtractionOperations
{
    /// <summary>Identifies the portable bounded parallel batch used by the actual texture export workflow.</summary>
    internal const string ParallelBatchId = "texture.extract.batch.parallel";

    /// <summary>Immutable format, executable identifier and display-key metadata for the declared texture routes.</summary>
    private static readonly ReadOnlyCollection<(TextureFileFormat Format, string Id, string NameKey)> _formats =
        Array.AsReadOnly<(TextureFileFormat Format, string Id, string NameKey)>(
        [
            (TextureFileFormat.Psx, "texture.extract.psx", "Texture.Extract.Psx"),
            (TextureFileFormat.Ps2Tex, "texture.extract.ps2-tex", "Texture.Extract.Ps2Tex"),
            (TextureFileFormat.NgcTex, "texture.extract.ngc-tex", "Texture.Extract.NgcTex"),
            (TextureFileFormat.NextGenTex, "texture.extract.next-gen-tex", "Texture.Extract.NextGenTex"),
            (TextureFileFormat.Pvr, "texture.extract.pvr", "Texture.Extract.Pvr"),
            (TextureFileFormat.XbxTextureFamily, "texture.extract.xbx-family", "Texture.Extract.XbxFamily"),
            (TextureFileFormat.XbxTex, "texture.extract.xbx-tex", "Texture.Extract.XbxTex"),
            (TextureFileFormat.XbxImg, "texture.extract.xbx-img", "Texture.Extract.XbxImg"),
            (TextureFileFormat.Thps4PcDatImg, "texture.extract.thps4-pc-dat-img", "Texture.Extract.Thps4PcDatImg"),
            (TextureFileFormat.Ps3Img, "texture.extract.ps3-img", "Texture.Extract.Ps3Img"),
            (TextureFileFormat.N64Tex, "texture.extract.n64-tex", "Texture.Extract.N64Tex"),
            (TextureFileFormat.Fnt, "texture.extract.fnt", "Texture.Extract.Fnt"),
            (TextureFileFormat.GbaImage, "texture.extract.gba-image", "Texture.Extract.GbaImage"),
            (TextureFileFormat.GbcImages, "texture.extract.gbc-images", "Texture.Extract.GbcImages"),
            (TextureFileFormat.NdsTextureBank, "texture.extract.nds-texture-bank", "Texture.Extract.NdsTextureBank"),
            (TextureFileFormat.Thps4J2MeSprites, "texture.extract.thps4-j2me-sprites", "Texture.Extract.Thps4J2MeSprites"),
            (TextureFileFormat.StandardImage, "texture.extract.standard-image", "Texture.Extract.StandardImage"),
            (TextureFileFormat.InfospaceImages, "texture.extract.infospace-images", "Texture.Extract.InfospaceImages")
        ]);

    /// <summary>Registers every declared texture route around one unchanged exporter without reading sources.</summary>
    /// <param name="registry">The application capability registry composed before workflow execution.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    /// <remarks>DS banks require their named texture companions and PS3 images require their VRAM companion.
    /// Next-generation Xenon dictionaries contain pixels; PS3 dictionaries use the original source-resolved VRAM
    /// twin when available and retain metadata-only results without it. That family has no universal companion
    /// requirement. The Xbox family retains filename-driven physical-file readers and their conditional companions.
    /// Registration preserves the readers' existing format and payload admission.</remarks>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var operation = new TextureExtractionOperation();
        foreach (var format in _formats)
        {
            RegisterFormat(registry, format, operation);
        }
        registry.Register<ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>,
            ParallelOperationResult<TextureExtractionRequest, TextureExtractionAttempt>>(
            new OperationCapability(ParallelBatchId, "TextureBrowser.ExtractAll", ["image"],
                ["windows", "linux", "macos"], []),
            new ParallelOperation<TextureExtractionRequest, TextureExtractionAttempt>(new TextureBatchExtractionOperation()));
    }

    /// <summary>Executes the matching texture registration, retaining the original dispatcher's unknown-format behavior.</summary>
    /// <param name="request">The unchanged borrowed source, detected format, names and complete export options.</param>
    /// <param name="cancellationToken">The original conversion token forwarded without replacement.</param>
    /// <returns>The original exporter counters, skipped state, success and applicable failure message.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="OperationCanceledException">The original conversion token is canceled.</exception>
    /// <remarks>Call from the existing CLI or background-worker boundary, never the UI thread. Only the matching
    /// registration is constructed per item. Source-specific companion admission remains in the original reader,
    /// and unknown formats retain the original dispatcher. The caller keeps the exact source and companions alive
    /// until processing completes.</remarks>
    internal static TextureExtractionResult Execute(TextureExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var format in _formats)
        {
            if (request.Format != format.Format)
            {
                continue;
            }
            var registry = new CapabilityRegistry();
            RegisterFormat(registry, format, new TextureExtractionOperation());
            return registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(format.Id, request,
                cancellationToken).GetAwaiter().GetResult();
        }
        return TextureExtractionOperation.Execute(request, cancellationToken);
    }

    /// <summary>Uses the same declaration and format guard for application composition and individual worker dispatch.</summary>
    /// <param name="registry">The application or single-item capability registry.</param>
    /// <param name="format">The private immutable format, executable identifier and localized display key.</param>
    /// <param name="operation">The unchanged exporter shared by the composed registrations.</param>
    /// <remarks>Dependencies describe invariant companion requirements, not current availability or source discovery.</remarks>
    private static void RegisterFormat(CapabilityRegistry registry,
        (TextureFileFormat Format, string Id, string NameKey) format, TextureExtractionOperation operation)
    {
        registry.Register<TextureExtractionRequest, TextureExtractionResult>(
            new OperationCapability(format.Id, format.NameKey, ["image"], ["windows", "linux", "macos"],
                format.Format switch
                {
                    TextureFileFormat.NdsTextureBank => ["nds-texture-companions"],
                    TextureFileFormat.Ps3Img => ["ps3-vram-companion"],
                    TextureFileFormat.Thps4J2MeSprites => ["thps4-j2me-sprite-companions"],
                    _ => []
                }),
            new TextureFormatExtractionOperation(format.Format, operation));
    }
}
