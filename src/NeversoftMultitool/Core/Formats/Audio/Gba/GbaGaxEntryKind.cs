namespace NeversoftMultitool.Core.Formats.Audio.Gba;

/// <summary>Which of a GAX ROM's two content kinds a catalog row names.</summary>
public enum GbaGaxEntryKind
{
    /// <summary>A sequenced song, rendered by <see cref="GaxRenderer" />.</summary>
    Song,

    /// <summary>One stored PCM wave from a sample bank.</summary>
    Sample
}
