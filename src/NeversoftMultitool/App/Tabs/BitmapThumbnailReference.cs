namespace NeversoftMultitool;

/// <summary>Captures an original bitmap occurrence and the width used by one immutable thumbnail request.</summary>
/// <param name="Entry">The original scanned row, retained by the thumbnail worker's source lease.</param>
/// <param name="EffectiveWidth">The captured width override or detection result; zero when the format owns its dimensions.</param>
internal sealed record BitmapThumbnailReference(RleFileEntry Entry, int EffectiveWidth);
