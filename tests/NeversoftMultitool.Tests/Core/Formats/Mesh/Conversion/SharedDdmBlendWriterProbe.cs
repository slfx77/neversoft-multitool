using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Records the admitted document and writer boundary without locating or starting Blender.</summary>
internal sealed class SharedDdmBlendWriterProbe : IModelWriter, IModelFidelityResolver
{
    /// <summary>The stable feature report selected by the owning test.</summary>
    internal ModelFidelityReport Fidelity { get; set; } = new([]);

    /// <summary>An original processing failure injected at one named writer phase.</summary>
    internal Exception? Failure { get; init; }

    /// <summary>The preflight, plan, resolve or write phase that propagates <see cref="Failure"/>.</summary>
    internal string? FailurePhase { get; init; }

    /// <summary>The exact options passed to dependency preflight.</summary>
    internal IReadOnlyDictionary<string, string>? PreflightOptions { get; private set; }

    /// <summary>The exact common options passed to pure planning.</summary>
    internal ModelConvertOptions? ConvertOptions { get; private set; }

    /// <summary>The independent prepared scene passed to the Shared writer.</summary>
    internal SharedModelDocument? Document { get; private set; }

    /// <summary>The publication request, or null when admission stopped before writing.</summary>
    internal ModelWriteRequest? WriteRequest { get; private set; }

    /// <summary>Each phase and its original token, in actual call order.</summary>
    internal List<(string Phase, CancellationToken Token)> Calls { get; } = [];

    /// <inheritdoc/>
    public string Format => "blend";

    /// <summary>Retains the caller's exact option bag without filesystem or executable activity.</summary>
    /// <param name="options">The borrowed preflight options.</param>
    /// <param name="cancellationToken">The exact processing token.</param>
    /// <returns>A probe-only environment with the supplied helper path.</returns>
    public ValueTask<ModelWriterEnvironment> PreflightAsync(IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken = default)
    {
        Observe("preflight", cancellationToken);
        PreflightOptions = options;
        return ValueTask.FromResult<ModelWriterEnvironment>(new ProbeEnvironment(options));
    }

    /// <summary>Retains the independent scene and common policy without lowering or mutating it.</summary>
    /// <param name="document">The prepared Shared scene.</param>
    /// <param name="environment">The exact probe environment.</param>
    /// <param name="options">The common output policy.</param>
    /// <param name="cancellationToken">The exact processing token.</param>
    /// <returns>The inseparable probe plan containing the selected feature rows.</returns>
    public ModelWritePlan Plan(SharedModelDocument document, ModelWriterEnvironment environment,
        ModelConvertOptions options, CancellationToken cancellationToken = default)
    {
        Observe("plan", cancellationToken);
        Document = document;
        ConvertOptions = options;
        return new ProbePlan(document, environment, options, Fidelity, cancellationToken);
    }

    /// <summary>Returns the completed feature report without creating any output.</summary>
    /// <param name="plan">The same source-bound plan.</param>
    /// <param name="cancellationToken">The exact processing token.</param>
    /// <returns>The owning test's explicit completed report.</returns>
    public ModelFidelityReport ResolveFidelity(ModelWritePlan plan, CancellationToken cancellationToken = default)
    {
        Observe("resolve", cancellationToken);
        Assert.Same(Document, plan.Document);
        return Fidelity;
    }

    /// <summary>Records publication admission and returns a completed receipt without starting an external tool.</summary>
    /// <param name="request">The exact destination and retained plan.</param>
    /// <param name="cancellationToken">The exact processing token.</param>
    /// <returns>A receipt whose report and path are supplied through the real adapter.</returns>
    public Task<ModelWriteResult> WriteAsync(ModelWriteRequest request, CancellationToken cancellationToken = default)
    {
        Observe("write", cancellationToken);
        WriteRequest = request;
        return Task.FromResult(new ModelWriteResult(ModelItemOutcome.Converted, request.OutputPath, 64, Fidelity));
    }

    /// <summary>Records a phase before propagating its original injected failure or cancellation.</summary>
    /// <param name="phase">The invariant writer phase.</param>
    /// <param name="cancellationToken">The original processing token.</param>
    private void Observe(string phase, CancellationToken cancellationToken)
    {
        Calls.Add((phase, cancellationToken));
        if (phase == FailurePhase && Failure is not null)
        {
            throw Failure;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Supplies only the environment required by this probe's inseparable test plan.</summary>
    /// <param name="options">The original preflight bag with its resolved helper.</param>
    private sealed class ProbeEnvironment(IReadOnlyDictionary<string, string> options)
        : ModelWriterEnvironment("blend", options, options["blender"], requiresExecutable: true)
    {
    }

    /// <summary>Binds this probe's source and feature rows without adding a second conversion implementation.</summary>
    /// <param name="document">The exact prepared scene.</param>
    /// <param name="environment">The probe environment.</param>
    /// <param name="options">The unchanged common output policy.</param>
    /// <param name="fidelity">The test's explicit feature rows.</param>
    /// <param name="cancellationToken">The original processing token.</param>
    private sealed class ProbePlan(SharedModelDocument document, ModelWriterEnvironment environment,
        ModelConvertOptions options, ModelFidelityReport fidelity, CancellationToken cancellationToken)
        : ModelWritePlan(document, environment, options, fidelity, cancellationToken)
    {
    }
}
