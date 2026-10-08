namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Counts actual prerequisite retirement so tests can detect premature or duplicate source disposal.</summary>
internal sealed class Vid1DecodedMediaInputOwner : IAsyncDisposable
{
    /// <summary>The number of disposal requests received from the source lifetime owner.</summary>
    internal int Disposals { get; private set; }

    /// <summary>Records retirement synchronously without introducing another asynchronous lifetime.</summary>
    public ValueTask DisposeAsync()
    {
        Disposals++;
        return ValueTask.CompletedTask;
    }
}
