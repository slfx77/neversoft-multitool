// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Which skater row layout an executable uses.</summary>
internal enum ThpsPsxSkaterLayout
{
    /// <summary>THPS1's retail rows: the prototype's stats with a six-line profile and no ability bytes.</summary>
    Thps1,

    /// <summary>The 2000 THPS2 prototypes' rows, the decompiled <c>SStats</c>.</summary>
    Thps2Prototype,

    /// <summary>The May 2000 THPS2 demo's rows: the prototype's decks and abilities without its stat words.</summary>
    Thps2Demo,

    /// <summary>The rows of retail THPS2 and the PlayStation THPS3 and THPS4.</summary>
    Retail
}

/// <summary>The ten ability bytes of a THPS2-era row, in row order.</summary>
/// <remarks>
///     Retail THPS2's stat editor (<c>statedit.bin</c>) labels its rows from the text pointers at 0x800C06F4 in this
///     order and edits career byte <c>48 + i</c> for row <c>i</c>; the main executable's stat routine at 0x800105E0
///     reads that byte, or <c>Ability[i]</c> outside a career, by the same index.
/// </remarks>
internal enum ThpsPsxAbility
{
    Air,
    HangTime,
    Ollie,
    Speed,
    Spin,
    Landing,
    Switch,
    RailBalance,
    LipBalance,
    Manuals
}

/// <summary>A skater's style: ability byte 10, the select screen's s2icon4/s2icon3/s2icon7 picture.</summary>
internal enum ThpsPsxSkaterStyle
{
    Vert = 0,
    Street = 1,
    AllAround = 2
}

/// <summary>A skater's stance: ability byte 11, the select screen's s2icon5/s2icon6 picture.</summary>
internal enum ThpsPsxSkaterStance
{
    Regular = 0,
    Goofy = 1
}

/// <summary>The four stat words of THPS1 and the THPS2 prototypes, in row order.</summary>
/// <remarks>
///     THPS1's select screen draws its bars in this order under the labels OLLIE, SPEED, AIR and BALANCE
///     (<c>selectp.bmp</c>), copying the four words in row order. The prototype's debug readout adds the deck's
///     ollie, speed, air and balance bonuses to them in the same order, although the decompilation names the first
///     word <c>Toughness</c>.
/// </remarks>
internal sealed record ThpsPsxSkaterBars(int Ollie, int Speed, int Air, int Balance);

/// <summary>
///     THPS1's six profile lines, labelled AGE, BORN, HOMETOWN, YEARS PRO, STANCE and HEIGHT on its select screen.
/// </summary>
internal sealed record ThpsPsxSkaterProfile(string Age, string Born, string Hometown, string YearsPro, string Stance,
    string Height);

/// <summary>A deck the skater may ride.</summary>
/// <param name="Name">The deck's name.</param>
/// <param name="Graphic">The bitmap the deck menu shows.</param>
/// <param name="TapesToUnlock">The tapes needed before the deck is offered; null where the value is unproven.</param>
/// <param name="Bonus">The deck's additions to the four stats; null where the row's values are unproven.</param>
internal sealed record ThpsPsxSkaterDeck(string Name, string Graphic, int? TapesToUnlock, ThpsPsxSkaterBars? Bonus);

/// <summary>One row of a PlayStation Tony Hawk's Pro Skater executable's skater table.</summary>
internal sealed record ThpsPsxSkater
{
    /// <summary>The row's index, which is the skater number the game uses.</summary>
    public required int Index { get; init; }

    /// <summary>The full name.</summary>
    public required string Name { get; init; }

    /// <summary>The short name of the THPS2-era rows.</summary>
    public string? ShortName { get; init; }

    /// <summary>The model file stems the row names, in row order, without empty slots.</summary>
    public required IReadOnlyList<string> Models { get; init; }

    /// <summary>The four stat bars of THPS1 and the THPS2 prototypes.</summary>
    public ThpsPsxSkaterBars? Bars { get; init; }

    /// <summary>THPS1's profile lines.</summary>
    public ThpsPsxSkaterProfile? Profile { get; init; }

    /// <summary>The ten abilities in <see cref="ThpsPsxAbility" /> order, or empty for THPS1.</summary>
    public IReadOnlyList<int> Abilities { get; init; } = [];

    /// <summary>The style, where the row carries ability bytes.</summary>
    public ThpsPsxSkaterStyle? Style { get; init; }

    /// <summary>The stance, where the row carries ability bytes.</summary>
    public ThpsPsxSkaterStance? Stance { get; init; }

    /// <summary>The eight decks.</summary>
    public required IReadOnlyList<ThpsPsxSkaterDeck> Decks { get; init; }

    /// <summary>The portrait bitmap of the THPS2-era rows.</summary>
    public string? Portrait { get; init; }

    /// <summary>The biography lines the select screen scrolls, in order.</summary>
    public IReadOnlyList<string> Biography { get; init; } = [];

    /// <summary>
    ///     Whether the skater can be chosen from the start; false for the secret skaters. The THPS2 prototype's select
    ///     screen tests this word before offering a skater. Null for THPS1, whose row has no such word.
    /// </summary>
    public bool? AvailableAtStart { get; init; }
}
