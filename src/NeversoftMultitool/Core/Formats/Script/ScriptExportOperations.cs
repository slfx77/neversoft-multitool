using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Registers the existing QB and TRG export implementation for single-item and sequential batch execution.</summary>
internal static class ScriptExportOperations
{
    /// <summary>The invariant single-script executable identifier, independent of existing CLI command names.</summary>
    internal const string ExportId = "script.export";

    /// <summary>The invariant sequential script-batch identifier, retaining the existing GUI callback and receipt policy.</summary>
    internal const string BatchId = "script.export.batch";

    /// <summary>Registers one existing script handler and its shared sequential wrapper without opening sources or outputs.</summary>
    /// <param name="registry">The application's existing capability registry, composed before execution begins.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">An operation identifier is already registered.</exception>
    /// <remarks>Both registrations borrow caller-owned sources and captured parses through the unchanged request.
    /// The batch forwards original callbacks, cancellation and publication receipts without creating a source or job owner.</remarks>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var handler = new ScriptExportOperation();
        registry.Register<ScriptExportRequest, ScriptExportOutcome>(
            new OperationCapability(ExportId, "Script.Export", ["script"],
                ["windows", "linux", "macos"], []), handler);
        registry.Register<SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>,
            IReadOnlyList<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>>(
            new OperationCapability(BatchId, "Script.ExportBatch", ["script"],
                ["windows", "linux", "macos"], []),
            new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(handler));
    }
}
