using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Provides a stream-only script input that rejects accidental eager byte-array access.</summary>
/// <param name="stream">Original cursor owned by the parser after opening.</param>
/// <param name="entryName">Original script basename retained in the parsed document.</param>
internal sealed class ScriptParserStreamSource(Stream stream, string entryName = "level.trg.n64") : AssetSource
{
    /// <summary>The preserved virtual source location.</summary>
    public override string DisplayName => "archive.pre::" + entryName;

    /// <summary>The original script basename passed through to parser output.</summary>
    public override string EntryName => entryName;

    /// <summary>The number of original stream requests.</summary>
    internal int OpenCount { get; private set; }

    /// <summary>The number of forbidden eager byte requests.</summary>
    internal int ReadBytesCount { get; private set; }

    /// <summary>Fails if the parser bypasses the source's stream access contract.</summary>
    public override byte[] ReadBytes()
    {
        ReadBytesCount++;
        throw new InvalidOperationException("The parser must use the original source cursor.");
    }

    /// <summary>Returns the original cursor and records stream-based parser access.</summary>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OpenCount++;
        return stream;
    }

    /// <summary>Reports that the synthetic trigger has no companion dependencies.</summary>
    public override bool CompanionExists(string nameWithExtension) => false;

    /// <summary>Reports that the synthetic trigger has no named companion.</summary>
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;

    /// <summary>Reports that the synthetic trigger has no companion of any extension.</summary>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;
}
