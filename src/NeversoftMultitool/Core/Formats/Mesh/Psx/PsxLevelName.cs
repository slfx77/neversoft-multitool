// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>One row of a PlayStation level table: the name the game prints and the geometry its trigger file loads.</summary>
/// <param name="Index">The row's position in the executable's table.</param>
/// <param name="Name">The in-game level name.</param>
/// <param name="GeometryFile">The level geometry file named by the row's trigger, in lower case.</param>
internal sealed record PsxLevelName(int Index, string Name, string GeometryFile)
{
    internal PsxSkaterLevelDetails? SkaterDetails { get; init; }

    /// <summary>The browser label for a named level: the in-game name, then the file name in brackets.</summary>
    /// <param name="name">The in-game level name.</param>
    /// <param name="fileName">The file the row shows, as it is spelled on the disc.</param>
    /// <returns>For example "Get to the Bank! (l1a1_g.psx)".</returns>
    internal static string Title(string name, string fileName) => $"{name} ({fileName})";
}

/// <summary>Verified fields from a Tony Hawk level table row.</summary>
internal sealed record PsxSkaterLevelDetails(string Location, string TriggerFile, string? SoundBank,
    bool? Competition, bool? Locked, string? MenuArtwork = null, string? AlternateArtwork = null)
{
    internal PsxMedalScores? MedalScores { get; init; }
    internal uint? TapesToUnlock { get; init; }
    internal uint? MedalsToUnlock { get; init; }
}

/// <summary>Score thresholds the competition judge reads from the level row.</summary>
internal sealed record PsxMedalScores(uint Gold, uint Silver, uint Bronze);
