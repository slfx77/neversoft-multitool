using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class AudioCandidateCancellationTests
{
    [Fact]
    public void PreCanceledSelection_DoesNotEnumerateOrProbeInputs()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        IEnumerable<string> Candidates()
        {
            Assert.Fail("A canceled scan must not enumerate input paths.");
            yield break;
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            AudioCommand.SelectNamedCandidatePaths(Candidates(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void Selection_ObservesCancellationBetweenCandidates()
    {
        using var cancellation = new CancellationTokenSource();
        var visited = 0;

        IEnumerable<string> Candidates()
        {
            visited++;
            yield return "foreign.txt";
            cancellation.Cancel();
            visited++;
            yield return "missing.dee";
            Assert.Fail("Scan continued after cancellation.");
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            AudioCommand.SelectNamedCandidatePaths(Candidates(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(2, visited);
    }
}