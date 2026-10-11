using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core;

/// <summary>Composes the application's actual portable executable registrations without owning workflow state.</summary>
internal static class ApplicationOperations
{
    /// <summary>Combines existing video registrations with the same script operations used by GUI and CLI callers.</summary>
    /// <returns>A fresh registry with the unchanged video descriptor and executable script item and batch handlers.</returns>
    /// <remarks>Registration does not read sources, acquire leases, discover codecs, create jobs or launch processes.
    /// Audio's conditional codec requirements remain outside this composition.</remarks>
    internal static CapabilityRegistry Create()
    {
        var registry = VideoConversionOperations.Create();
        ScriptExportOperations.Register(registry);
        return registry;
    }
}
