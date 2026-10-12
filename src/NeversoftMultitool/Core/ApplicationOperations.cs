using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core;

/// <summary>Composes the application's actual portable executable registrations without owning workflow state.</summary>
internal static class ApplicationOperations
{
    /// <summary>Combines existing video and script registrations with the admitted managed audio operations.</summary>
    /// <returns>A fresh registry with executable handlers and their actual managed or companion requirements.</returns>
    /// <remarks>Registration does not read sources, acquire leases, discover codecs, create jobs or launch processes.
    /// Audio formats requiring conditional external codecs retain their existing conversion paths.</remarks>
    internal static CapabilityRegistry Create()
    {
        var registry = VideoConversionOperations.Create();
        ScriptExportOperations.Register(registry);
        AudioConversionOperations.Register(registry);
        return registry;
    }
}
