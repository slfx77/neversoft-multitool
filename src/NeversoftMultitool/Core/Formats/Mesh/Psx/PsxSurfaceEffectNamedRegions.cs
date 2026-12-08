// SPDX-License-Identifier: 0BSD

using System.Collections.Frozen;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The files a build names in its code as the regions it passes to the colour-pulse or texture-wibble routine
///     outside the render setup, each with the routines that run on it, read by
///     <see cref="PsxSurfaceEffectRegionReader" />.
/// </summary>
/// <remarks>
///     Names are compared without case, as Spider-Man final's own name compare (0x8005F1D4) folds A-Z and its level
///     scripts load "Fire" as well as "fire". Each name is kept as the executable spells it. Two sets are equal when
///     they hold the same names with the same routines.
/// </remarks>
internal sealed class PsxSurfaceEffectNamedRegions : IEquatable<PsxSurfaceEffectNamedRegions>
{
    private readonly FrozenDictionary<string, PsxSurfaceEffectKinds> _kinds;

    private PsxSurfaceEffectNamedRegions(FrozenDictionary<string, PsxSurfaceEffectKinds> kinds)
    {
        _kinds = kinds;
    }

    /// <summary>No named region: the build passes nothing outside the render setup, or nothing by name.</summary>
    internal static PsxSurfaceEffectNamedRegions None { get; } =
        new(new Dictionary<string, PsxSurfaceEffectKinds>().ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));

    /// <summary>How many files are named.</summary>
    internal int Count => _kinds.Count;

    /// <summary>The routines that run on a named file, or <see cref="PsxSurfaceEffectKinds.None" /> for any other.</summary>
    /// <param name="name">The file's stem, in any case.</param>
    internal PsxSurfaceEffectKinds this[string name] => _kinds.GetValueOrDefault(name);

    /// <summary>Collects names and routines, joining the routines of a name given more than once in any case.</summary>
    /// <param name="kinds">Each name with routines that run on it.</param>
    /// <returns>The set, or <see cref="None" /> when no name is given.</returns>
    internal static PsxSurfaceEffectNamedRegions Create(IEnumerable<KeyValuePair<string, PsxSurfaceEffectKinds>> kinds)
    {
        var merged = new Dictionary<string, PsxSurfaceEffectKinds>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, kind) in kinds)
        {
            merged[name] = merged.GetValueOrDefault(name) | kind;
        }

        return merged.Count == 0 ? None : new PsxSurfaceEffectNamedRegions(merged.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether a file is named.</summary>
    /// <param name="name">The file's stem, in any case.</param>
    /// <returns>Whether it is.</returns>
    internal bool Contains(string name) => _kinds.ContainsKey(name);

    /// <inheritdoc />
    public bool Equals(PsxSurfaceEffectNamedRegions? other) =>
        other is not null && (ReferenceEquals(this, other) || (other._kinds.Count == _kinds.Count &&
            _kinds.All(entry => other._kinds.TryGetValue(entry.Key, out var kinds) && kinds == entry.Value)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as PsxSurfaceEffectNamedRegions);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = 0;
        foreach (var (name, kinds) in _kinds)
        {
            hash ^= HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(name), kinds);
        }

        return hash;
    }

    /// <summary>The names and their routines in name order, for messages.</summary>
    /// <returns>For example "expgrnd: Wibbles; fire: Pulses, Wibbles".</returns>
    public override string ToString() => string.Join("; ",
        _kinds.OrderBy(static entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static entry => $"{entry.Key}: {entry.Value}"));
}
