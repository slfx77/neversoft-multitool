using System.Runtime.CompilerServices;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Session-local preview identity. Entries are compared by reference so two
///     same-named files, archive entries, or cue children cannot share a cached conversion.
/// </summary>
internal readonly struct AudioPreviewCacheKey : IEquatable<AudioPreviewCacheKey>
{
    private readonly object? _parentIdentity;

    public AudioPreviewCacheKey(object parentIdentity, int? sampleIndex, int sampleRate, string? renderProfile = null)
    {
        ArgumentNullException.ThrowIfNull(parentIdentity);
        _parentIdentity = parentIdentity;
        SampleIndex = sampleIndex;
        SampleRate = sampleRate;
        RenderProfile = renderProfile;
    }

    public int? SampleIndex { get; }
    public int SampleRate { get; }
    public string? RenderProfile { get; }

    public bool Equals(AudioPreviewCacheKey other)
    {
        return ReferenceEquals(_parentIdentity, other._parentIdentity)
               && SampleIndex == other.SampleIndex
               && SampleRate == other.SampleRate
               && RenderProfile == other.RenderProfile;
    }

    public override bool Equals(object? obj)
    {
        return obj is AudioPreviewCacheKey other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(
            _parentIdentity is null ? 0 : RuntimeHelpers.GetHashCode(_parentIdentity),
            SampleIndex,
            SampleRate,
            RenderProfile);
    }

    public static bool operator ==(AudioPreviewCacheKey left, AudioPreviewCacheKey right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(AudioPreviewCacheKey left, AudioPreviewCacheKey right)
    {
        return !left.Equals(right);
    }
}
