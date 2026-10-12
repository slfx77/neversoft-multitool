using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core;

/// <summary>Composes the application's actual portable executable registrations without owning workflow state.</summary>
internal static class ApplicationOperations
{
    /// <summary>Combines the existing video, script, audio, archive, texture and bitmap and model executable operations.</summary>
    /// <returns>A fresh registry with executable handlers and their actual managed or companion requirements.</returns>
    /// <remarks>Registration does not read sources, acquire leases, discover codecs, create jobs or launch processes.
    /// Conditional codec, disc, PAK and NextGen texture routes retain their existing conversion paths.</remarks>
    internal static CapabilityRegistry Create()
    {
        var registry = VideoConversionOperations.Create();
        ScriptExportOperations.Register(registry);
        AudioConversionOperations.Register(registry);
        ArchiveExtractionOperations.Register(registry);
        TextureExtractionOperations.Register(registry);
        BitmapConversionOperations.Register(registry);
        ModelExportOperations.Register(registry);
        GbaClipExportOperations.Register(registry);
        return registry;
    }
}
