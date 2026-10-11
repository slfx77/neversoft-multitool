namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>Retains one adopted generated file until its exact directory entry can be deleted successfully.</summary>
internal sealed class TransactionalTemporaryFile : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly string _path;
    private bool _deleted;

    /// <summary>Normalizes the adopted generated-file path once without taking ownership of its directory.</summary>
    /// <param name="path">The exact generated stage or prepared-input file explicitly transferred by its creator.</param>
    /// <exception cref="ArgumentException">The path is blank or cannot be normalized.</exception>
    internal TransactionalTemporaryFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    /// <summary>Deletes only the adopted file; a failed delete remains retryable and completed repeats are harmless.</summary>
    /// <returns>A completed operation after deletion or confirmation that the file is absent.</returns>
    /// <exception cref="IOException">The file cannot be deleted; ownership is retained for retry.</exception>
    /// <exception cref="UnauthorizedAccessException">Access is denied; ownership is retained for retry.</exception>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (!_deleted)
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }
                _deleted = true;
            }
        }

        return ValueTask.CompletedTask;
    }
}
