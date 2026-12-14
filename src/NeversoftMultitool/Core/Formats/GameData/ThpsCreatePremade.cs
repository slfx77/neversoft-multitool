// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One pre-made Create-A-Skater from THPS2's editor overlay, its parts resolved against cretex.bin.</summary>
/// <param name="Name">The skater's name.</param>
/// <param name="Hometown">The skater's hometown.</param>
/// <param name="Age">The age, 5 to 55.</param>
/// <param name="Style">The Style row's choice, numbered as a skater row's style byte.</param>
/// <param name="Stance">The Stance row's choice, numbered as a skater row's stance byte.</param>
/// <param name="Weight">The weight in pounds, 70 to 145.</param>
/// <param name="CapHue">The Cap color row's choice, one of 36.</param>
/// <param name="ShirtHue">The Shirt color row's choice, one of 36.</param>
/// <param name="SleeveHue">The Sleeve color row's choice, one of 36.</param>
/// <param name="PantsHue">The Pants color row's choice, one of 36.</param>
/// <param name="Head">The index into <see cref="ThpsCreateParts.Heads" />; null for a head added in code.</param>
/// <param name="CodeHead">For a head the game adds in code, which of its three (0 to 2); otherwise null.</param>
/// <param name="Torso">The index of the plain shirt in <see cref="ThpsCreateParts.UpperBodies" />.</param>
/// <param name="Logo">The index of the shirt's logo (a tattoo on a bare torso); null for none.</param>
/// <param name="Legs">The index into <see cref="ThpsCreateParts.LowerBodies" />.</param>
/// <param name="Socks">The index into <see cref="ThpsCreateParts.Socks" />.</param>
/// <param name="Shoes">The index into <see cref="ThpsCreateParts.Shoes" />.</param>
/// <param name="BuildMode">The skater builder's mode: 0 ordinary, 1 child (drawn smaller, with the child weights), 2 the head-only weights.</param>
internal sealed record ThpsCreatePremade(
    string Name,
    string Hometown,
    int Age,
    ThpsPsxSkaterStyle Style,
    ThpsPsxSkaterStance Stance,
    int Weight,
    int CapHue,
    int ShirtHue,
    int SleeveHue,
    int PantsHue,
    int? Head,
    int? CodeHead,
    int Torso,
    int? Logo,
    int Legs,
    int Socks,
    int Shoes,
    int BuildMode);
