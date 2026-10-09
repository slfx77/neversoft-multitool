namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Observes exact input retirement, including a held or failed release attempt.</summary>
internal sealed class DdmWorldTestOwner : IAsyncDisposable
{
    /// <summary>Gets the number of attempts made against this exact owner.</summary>
    internal int Attempts { get; private set; }

    /// <summary>Gets or sets the number of attempts that must retain the input and fail.</summary>
    internal int FailuresRemaining { get; set; }

    /// <summary>Gets the exact failure used to check that cleanup does not replace the cause.</summary>
    internal IOException Failure { get; } = new("The original world input is still held.");

    /// <summary>Gets a signal that retirement has begun.</summary>
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets or sets an optional gate representing an input reader still draining.</summary>
    internal Task? ReleaseGate { get; set; }

    /// <summary>Gets whether a release completed successfully.</summary>
    internal bool Released { get; private set; }

    /// <summary>Releases only after the gate and any deliberately failed attempts finish.</summary>
    public async ValueTask DisposeAsync()
    {
        Attempts++;
        Entered.TrySetResult();
        if (ReleaseGate is { } gate)
        {
            await gate.ConfigureAwait(false);
        }
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            throw Failure;
        }
        Released = true;
    }
}
