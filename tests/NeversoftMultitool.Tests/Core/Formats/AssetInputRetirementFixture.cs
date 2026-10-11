namespace NeversoftMultitool.Tests.Core.Formats;

/// <summary>Records ordered retirement attempts and exposes one repeatable close failure.</summary>
/// <param name="name">The resource label recorded on each retirement attempt.</param>
/// <param name="order">The shared attempt order observed by the test.</param>
/// <param name="failures">How many attempts throw the same failure before retirement succeeds.</param>
internal sealed class AssetInputRetirementFixture(string name, List<string> order, int failures = 0) : IDisposable
{
    private int _failuresRemaining = failures;

    /// <summary>Gets the exact exception propagated by each unsuccessful attempt.</summary>
    internal IOException Failure { get; } = new($"{name} is still busy.");

    /// <summary>Gets the number of attempted resource releases.</summary>
    internal int Attempts { get; private set; }

    /// <summary>Gets the number of successful resource releases.</summary>
    internal int SuccessfulDisposals { get; private set; }

    /// <summary>Records this attempt, throwing the retained exception until the configured failures are exhausted.</summary>
    /// <exception cref="IOException">This attempt is one of the configured unsuccessful releases.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3877",
        Justification = "Injected input-close failures verify retained prerequisites and explicit retry before source release.")]
    public void Dispose()
    {
        order.Add(name);
        Attempts++;
        if (_failuresRemaining > 0)
        {
            _failuresRemaining--;
            throw Failure;
        }

        SuccessfulDisposals++;
    }
}
