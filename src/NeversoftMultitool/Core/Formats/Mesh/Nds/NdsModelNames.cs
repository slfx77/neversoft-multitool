namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The authored names for one container's model sets and their pieces.</summary>
public sealed class NdsModelNames(
    IReadOnlyDictionary<uint, string> sets,
    IReadOnlyDictionary<(uint IdA, uint IdB), string> pieces,
    IReadOnlyDictionary<(uint IdA, uint IdB), uint> clips)
{
    public static NdsModelNames Empty { get; } = new(
        new Dictionary<uint, string>(),
        new Dictionary<(uint, uint), string>(),
        new Dictionary<(uint, uint), uint>());

    /// <summary>Set id to authored name.</summary>
    public IReadOnlyDictionary<uint, string> Sets { get; } = sets;

    /// <summary>
    ///     The clip a piece owns, in the carts that spell animation with one opaque
    ///     id per model rather than an indexed library. The manifest record carries
    ///     it beside the geometry pair, which is the only place the link exists:
    ///     Downhill Jam's and Proving Ground's animation ids are a population of
    ///     their own, hashing onto no name and matching no geometry id.
    /// </summary>
    public uint AnimationIdFor(uint idA, uint idB)
    {
        return clips.TryGetValue((idA, idB), out var id) ? id : 0;
    }

    /// <summary>The artist's own name for one piece of a set, when the cart carries it.</summary>
    public string? PieceName(uint idA, uint idB)
    {
        return pieces.TryGetValue((idA, idB), out var name) ? name : null;
    }

    /// <summary>
    ///     The export stem for one model, or null to keep its filename.
    ///     A gameplay entity is its own one-piece set — its two ids are equal — so its
    ///     set name IS the model's name and a piece suffix would only repeat it.
    /// </summary>
    public string? StemFor(uint idA, uint idB)
    {
        if (!Sets.TryGetValue(idA, out var set))
        {
            return null;
        }

        var stem = NdsSetNames.ToStem(set);
        if (idA == idB)
        {
            return stem;
        }

        return pieces.TryGetValue((idA, idB), out var piece)
            ? $"{stem}__{NdsSetNames.ToStem(piece)}"
            : $"{stem}__{idB:x8}";
    }
}
