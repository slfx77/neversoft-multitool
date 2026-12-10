// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>The Create-A-Skater choices of THPS2, THPS3 and THPS4, read from cretex.bin.</summary>
/// <param name="Heads">The face choices, in menu order.</param>
/// <param name="UpperBodies">The shirt choices, in menu order.</param>
/// <param name="LowerGeometries">The lower-body geometries with their second-texture byte.</param>
/// <param name="LowerBodies">The trouser and shorts choices, in menu order.</param>
/// <param name="Socks">The sock choices.</param>
/// <param name="Shoes">The shoe choices.</param>
internal sealed record ThpsCreateParts(
    IReadOnlyList<ThpsCreateHead> Heads,
    IReadOnlyList<ThpsCreateUpperBody> UpperBodies,
    IReadOnlyList<ThpsCreateLowerGeometry> LowerGeometries,
    IReadOnlyList<ThpsCreateLowerBody> LowerBodies,
    IReadOnlyList<ThpsCreateTexture> Socks,
    IReadOnlyList<ThpsCreateTexture> Shoes);

/// <summary>One face choice.</summary>
/// <param name="Geometry">The sk2def head geometry group, such as "capforward".</param>
/// <param name="Face">The face texture file.</param>
/// <param name="Top">The texture file for a cap, helmet or hat; null when the head has none.</param>
/// <param name="Label">The menu label.</param>
/// <param name="Hidden">Whether the menu's step skips the face (the staff faces of THPS2).</param>
/// <param name="Tone">The skin tone the editor groups the face under: the face file name's eighth character.</param>
internal sealed record ThpsCreateHead(string Geometry, string Face, string? Top, string Label, bool Hidden, int Tone);

/// <summary>One shirt choice.</summary>
/// <param name="Geometry">The sk2def upper-body geometry group, such as "longsleve".</param>
/// <param name="LogoOf">For a brand-logo shirt, the index of the plain shirt it varies; null for a plain shirt.</param>
/// <param name="Chest">The chest texture file.</param>
/// <param name="Bicep">The upper-arm texture file.</param>
/// <param name="Forearm">The forearm texture file; null when the sleeve covers the forearm.</param>
/// <param name="Hand">The hand texture file.</param>
/// <param name="Label">The menu label.</param>
internal sealed record ThpsCreateUpperBody(
    string Geometry, int? LogoOf, string Chest, string Bicep, string? Forearm, string Hand, string Label);

/// <summary>One lower-body geometry and the byte the editor copies onto its choices.</summary>
/// <param name="Geometry">The sk2def lower-body geometry group.</param>
/// <param name="SecondTexture">
///     Whether the skater builder applies a second texture to it; set for the shorts, kneepad and tied geometries.
/// </param>
internal sealed record ThpsCreateLowerGeometry(string Geometry, bool SecondTexture);

/// <summary>One trouser or shorts choice.</summary>
/// <param name="Geometry">The sk2def lower-body geometry group.</param>
/// <param name="Texture">The texture file.</param>
/// <param name="Label">The menu label.</param>
internal sealed record ThpsCreateLowerBody(string Geometry, string Texture, string Label);

/// <summary>One sock or shoe choice.</summary>
/// <param name="Texture">The texture file.</param>
/// <param name="Label">The menu label.</param>
internal sealed record ThpsCreateTexture(string Texture, string Label);
