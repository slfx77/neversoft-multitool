using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Observes allocating fallback reads or supplies an exclusive stream path that forbids ReadBytes.</summary>
internal sealed class VideoStreamingTestSource : AssetSource
{
    private readonly byte[] _bytes;
    private readonly Action? _afterRead;
    private readonly Func<CancellationToken, Stream>? _open;

    /// <summary>Retains tiny independent data and the exact boundary behavior needed by a source test.</summary>
    /// <param name="bytes">The fallback bytes.</param>
    /// <param name="afterRead">An optional synchronous legacy-read callback, such as cancellation.</param>
    /// <param name="open">An optional stream-only path; its presence makes byte reads fail.</param>
    internal VideoStreamingTestSource(byte[] bytes, Action? afterRead = null,
        Func<CancellationToken, Stream>? open = null)
    {
        _bytes = bytes;
        _afterRead = afterRead;
        _open = open;
    }

    /// <summary>A stable synthetic archive identity requiring the source branch in production conversion.</summary>
    public override string DisplayName => "synthetic.archive::video/intro.vid";

    /// <summary>The unchanged filename used by the actual native converter route.</summary>
    public override string EntryName => "intro.vid";

    /// <summary>The number of allocating fallback calls, including forbidden attempts.</summary>
    internal int Reads { get; private set; }

    /// <summary>Returns the legacy bytes or detects an accidental allocating read on the stream-only route.</summary>
    /// <returns>The independent fallback payload.</returns>
    public override byte[] ReadBytes()
    {
        Reads++;
        if (_open is not null)
        {
            throw new InvalidOperationException("The production route must open the stream instead of allocating ReadBytes.");
        }
        _afterRead?.Invoke();
        return _bytes;
    }

    /// <summary>Runs either the actual base fallback or the test's observed stream-opening callback.</summary>
    /// <param name="cancellationToken">The exact caller token.</param>
    /// <returns>The stream whose ownership remains with the caller.</returns>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        return _open is null ? base.OpenRead(cancellationToken) : _open(cancellationToken);
    }

    /// <summary>Declares that this tiny synthetic source has no companion data.</summary>
    /// <param name="nameWithExtension">Unused name.</param>
    /// <returns>False.</returns>
    public override bool CompanionExists(string nameWithExtension) => false;

    /// <summary>Returns no companion for the unused name.</summary>
    /// <param name="nameWithExtension">Unused name.</param>
    /// <returns>Null.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;

    /// <summary>Returns no companion for unused candidate names.</summary>
    /// <param name="stem">Unused stem.</param>
    /// <param name="extensions">Unused suffixes.</param>
    /// <param name="subdirs">Unused directories.</param>
    /// <returns>Null.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;
}
