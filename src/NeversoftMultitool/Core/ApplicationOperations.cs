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
    /// <summary>Combines video, script, audio, archive, texture, bitmap, model and GBA clip executable operations.</summary>
    /// <returns>A fresh registry with executable handlers and their actual managed or companion requirements.</returns>
    /// <remarks>Registration does not read sources, acquire leases, discover codecs, create jobs or launch processes.
    /// Registered PAK, disc and next-generation texture routes retain source-specific companion and key admission.
    /// Descriptors list only invariant dependencies; conditional audio codecs and the specialized
    /// <c>XbxTexCommand</c> CLI keep their existing conversion paths.</remarks>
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
