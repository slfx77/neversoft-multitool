using System.Collections.ObjectModel;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

/// <summary>
///     Authored PakSkin DIRECT setup writes. Missing registers remain unknown; a setup
///     does not declare the effective PRIM/PRMODE state of a later VU-generated draw.
/// </summary>
public sealed class Ps2GsSetupState : IEquatable<Ps2GsSetupState>
{
    private readonly ReadOnlyCollection<Ps2GsRegisterWrite> _writes;

    /// <summary>Copies an ordered setup packet without inheriting unspecified GS state.</summary>
    public Ps2GsSetupState(int directOffset, ulong gifTagLow, ulong gifTagHigh,
        bool isComplete, IEnumerable<Ps2GsRegisterWrite> writes)
    {
        ArgumentNullException.ThrowIfNull(writes);
        DirectOffset = directOffset;
        GifTagLow = gifTagLow;
        GifTagHigh = gifTagHigh;
        IsComplete = isComplete;
        _writes = Array.AsReadOnly(writes.ToArray());
    }

    /// <summary>Byte offset of the source DIRECT command, excluded from material equality.</summary>
    public int DirectOffset { get; }

    /// <summary>Unmodified low half of the setup GIF tag.</summary>
    public ulong GifTagLow { get; }

    /// <summary>Unmodified high half of the setup GIF tag.</summary>
    public ulong GifTagHigh { get; }

    /// <summary>Whether the complete DIRECT payload is exactly this one A+D packet.</summary>
    public bool IsComplete { get; }

    /// <summary>All register writes in authored order, including unrecognized addresses.</summary>
    public IReadOnlyList<Ps2GsRegisterWrite> Writes => _writes;

    /// <summary>Last authored TEX0_1 value, or unknown when absent.</summary>
    public ulong? Tex0 => LastValue(0x06);

    /// <summary>Last authored TEX1_1 value, or unknown when absent.</summary>
    public ulong? Tex1 => LastValue(0x14);

    /// <summary>Last authored CLAMP_1 value, including an explicitly written zero.</summary>
    public ulong? Clamp => LastValue(0x08);

    /// <summary>Last authored ALPHA_1 value, or unknown when absent.</summary>
    public ulong? Alpha => LastValue(0x42);

    /// <summary>Last authored TEST_1 value, or unknown when absent.</summary>
    public ulong? Test => LastValue(0x47);

    /// <inheritdoc />
    public bool Equals(Ps2GsSetupState? other)
    {
        return other is not null && GifTagLow == other.GifTagLow && GifTagHigh == other.GifTagHigh
            && IsComplete == other.IsComplete && _writes.SequenceEqual(other._writes);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Ps2GsSetupState other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(GifTagLow);
        hash.Add(GifTagHigh);
        hash.Add(IsComplete);
        foreach (var write in _writes)
        {
            hash.Add(write);
        }

        return hash.ToHashCode();
    }

    private ulong? LastValue(ulong register)
    {
        for (var i = _writes.Count - 1; i >= 0; i--)
        {
            if ((_writes[i].Register & 0xFF) == register)
            {
                return _writes[i].Value;
            }
        }

        return null;
    }
}
