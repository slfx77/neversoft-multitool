// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Owns one generated compressed OMA input and its original validated soundtrack metadata.</summary>
/// <remarks>The original PSMF cursor stays caller-owned. This input adds no presentation clock or decoder-priming policy.</remarks>
internal sealed class PsmfPreparedAudio : IAsyncDisposable
{
    private readonly TransactionalTemporaryFile _owner;

    /// <summary>Adopts the exact private file owner only after the existing bounded OMA preparation succeeds.</summary>
    /// <param name="preparedPath">The generated private OMA path passed to subsequent decoders.</param>
    /// <param name="metadata">The original complete selected ATRAC soundtrack metadata.</param>
    /// <param name="owner">The retryable owner of that exact generated file.</param>
    internal PsmfPreparedAudio(string preparedPath, PsmfAudioProbeResult metadata, TransactionalTemporaryFile owner)
    {
        PreparedPath = preparedPath;
        Metadata = metadata;
        _owner = owner;
    }

    /// <summary>The generated compressed file retained until all borrowing decoders retire.</summary>
    internal string PreparedPath { get; }

    /// <summary>The validated original channel, frame geometry and encoded-duration metadata.</summary>
    internal PsmfAudioProbeResult Metadata { get; }

    /// <summary>Deletes only the adopted generated file; failed deletion remains retryable and completed repeats are harmless.</summary>
    /// <returns>Completion after the existing transactional file owner has retired.</returns>
    /// <exception cref="IOException">The file remains in use or cannot be deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The generated file cannot be deleted with current access.</exception>
    public ValueTask DisposeAsync() => _owner.DisposeAsync();
}
