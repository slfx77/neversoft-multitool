// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The parts Spider-Man (PlayStation) hides on a figure with its per-part mask, for the figures whose default the
///     leaf rule (<see cref="PsxMeshSemantics.FindAlternateLeafObjectGroups" />) does not already give. A hidden part
///     stays a group the user can switch on.
/// </summary>
/// <remarks>
///     <para>
///         The renderer skips the polygons of part i when bit i of the item's mask is set (item +0x190 for parts
///         0-31, +0x194 for 32-63; SLUS_008.75 0x80077570-0x80077598) and still transforms the part. Part i is
///         mesh i and the tool's object i by position (<see cref="PsxMeshSemantics.GetCharacterMeshIndex" />), not
///         the item's Model field. The files store no mask: the values come from shell.bin's viewer switch and the
///         figures' overlays, so a row applies only to a version 4 super with its stem and the part structure the
///         mask was read for (part count, the hashes of the named parts, the vertex and face counts of the unnamed
///         ones), and only in a build whose shell.bin tables were read and whose viewer shows the figure as the type
///         the row was read with. Any other file is drawn as before.
///     </para>
///     <para>
///         That keeps the rows to the builds they were read in. symbi_02 (viewer type 324) and torch (704) have
///         their rows in the 2000-9-1 final and the 2000-6-12 prototype. softspot has no viewer row; its mask is
///         stored by mysterio.bin, with the same values in the final (+0x6490, +0x6804) and the 2000-6-12 prototype
///         (+0x67F4, +0x6B68). Enter Electro ships a symbi_02.psx of the same structure, but its viewer has no row
///         and no switch case for it, so there the file is drawn whole, as before.
///     </para>
///     <para>
///         Figures the existing rules already draw as the game does are not listed: spidey hides 6 and 11,
///         carnage 14 and 18 and rhino 16 (its gameplay default; the character viewer draws both heads) by the leaf
///         rule; scorpion 17-23, docock 18-45 and superock 17-44 are controller boxes the spline rule never draws;
///         venom hides nothing.
///     </para>
/// </remarks>
internal sealed class PsxSpiderManPartMasks
{
    private const string SoftspotSet = "psx.mask.softspot";

    private static readonly Row[] Rows =
    [
        // Viewer switch type 324 (shell.bin+0x5628-0x575C) sets mask |= 0x8000; gameplay (simby.bin+0xD808-0xD840)
        // keeps 15 hidden while +0x35C & 0x2 is clear and swaps to (mask | 7) & ~0x8000 while it is set.
        new("symbi_02", 16, 324,
        [
            PartCheck.Named(0, "Spidey_Symbiote_Base01"),
            PartCheck.Named(1, "Spidey_Symbiote_Leg03"),
            PartCheck.Named(2, "Spidey_Symbiote_Leg02"),
            PartCheck.Shape(15, 13, 12)
        ], [], BuildSymbiote),

        // mysterio.bin constructor +0x63C0 binds "softspot" and stores mask 12 at +0x6490; +0x6804 later stores
        // 10 while +0xDE is 51-99 and 6 while it is below 51. Part 0 is always drawn. The viewer does not show it.
        new("softspot", 4, null,
        [
            PartCheck.Named(0, "Spidey_Mysterio_Softspot_DUMMY"),
            PartCheck.Shape(1, 17, 12),
            PartCheck.Shape(2, 14, 11),
            PartCheck.Shape(3, 8, 5)
        ], [], BuildSoftspot),

        // No code writes torch's mask (torch.bin, viewer type 704: light only), so the game draws Head01 and
        // HeadFlame together although the leaf rule pairs them.
        new("torch", 28, 704,
        [
            PartCheck.Named(19, "Spidey_Torch_Head01"),
            PartCheck.Named(20, "Spidey_Torch_HeadFlame")
        ], [19, 20], static _ => [])
    ];

    private readonly int[] _drawnTogether;

    private PsxSpiderManPartMasks(IReadOnlyList<PsxVisibilityGroupDefinition> definitions, int[] drawnTogether)
    {
        Definitions = definitions;
        _drawnTogether = drawnTogether;
    }

    /// <summary>The groups for the parts the game hides, in the order a list shows them.</summary>
    internal IReadOnlyList<PsxVisibilityGroupDefinition> Definitions { get; }

    /// <summary>
    ///     Finds the row for a file whose stem and part structure match the figure the mask was read for, in a build
    ///     whose viewer shows that figure as the type the row was read with.
    /// </summary>
    /// <param name="fileName">The model's file name.</param>
    /// <param name="file">The parsed model.</param>
    /// <param name="shell">The shell.bin tables beside the file, or null when there are none.</param>
    /// <returns>The figure's masks, or null when no row applies or the build has no shell.bin tables.</returns>
    internal static PsxSpiderManPartMasks? TryMatch(string fileName, PsxMeshFile file, PsxSpiderManShell? shell)
    {
        if (shell is null)
        {
            return null;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        foreach (var row in Rows)
        {
            if (row.Matches(stem, file, shell))
            {
                return new PsxSpiderManPartMasks(row.Build(file), row.DrawnTogether);
            }
        }

        return null;
    }

    /// <summary>Whether the game always draws both parts, so a leaf pair of them is not a choice.</summary>
    /// <param name="firstPart">One part index.</param>
    /// <param name="secondPart">The other part index.</param>
    /// <returns>True when both parts are drawn together.</returns>
    internal bool DrawsBoth(int firstPart, int secondPart) =>
        Array.IndexOf(_drawnTogether, firstPart) >= 0 && Array.IndexOf(_drawnTogether, secondPart) >= 0;

    private static PsxVisibilityGroupDefinition[] BuildSymbiote(PsxMeshFile file) =>
    [
        new PsxVisibilityGroupDefinition(
            "psx.mask.symbi_02.015",
            $"{PartName(file, 15)} instead of {PartName(file, 0)}, {PartName(file, 1)} and {PartName(file, 2)}",
            false,
            ModelVisibilityGroupSource.EnginePartMask,
            "shell.bin viewer switch, type 324: mask |= 0x8000 (hides 15); " +
            "simby.bin+0xD808: with +0x35C & 0x2 set, (mask | 7) & ~0x8000 (hides 0-2)",
            null,
            new HashSet<int> { 15 },
            new HashSet<int> { 0, 1, 2 })
    ];

    private static PsxVisibilityGroupDefinition[] BuildSoftspot(PsxMeshFile file) =>
    [
        SoftspotState(file, 1, "mysterio.bin+0x6490: mask = 12 (hides 2 and 3)"),
        SoftspotState(file, 2, "mysterio.bin+0x6804: mask = 10 (hides 1 and 3) while +0xDE is 51-99"),
        SoftspotState(file, 3, "mysterio.bin+0x6804: mask = 6 (hides 1 and 2) while +0xDE is below 51")
    ];

    private static PsxVisibilityGroupDefinition SoftspotState(PsxMeshFile file, int part, string sourceReference) =>
        new(
            $"{SoftspotSet}.{part:D3}",
            part == 1 ? $"{PartName(file, part)}, state 1 (start)" : $"{PartName(file, part)}, state {part}",
            part == 1,
            ModelVisibilityGroupSource.EnginePartMask,
            sourceReference,
            SoftspotSet,
            new HashSet<int> { part },
            new HashSet<int>())
        {
            ExclusiveSetNeedsOne = true
        };

    private static string PartName(PsxMeshFile file, int part) =>
        PsxGeometryHelpers.ResolvePsxMeshName(file, PsxMeshSemantics.GetCharacterMeshIndex(file, part));

    /// <summary>
    ///     One figure: the file it was read for, the type the viewer shows it as (null for a figure the viewer does
    ///     not show) and the groups its mask gives.
    /// </summary>
    private sealed record Row(
        string Stem,
        int PartCount,
        int? ViewerType,
        PartCheck[] Checks,
        int[] DrawnTogether,
        Func<PsxMeshFile, PsxVisibilityGroupDefinition[]> Build)
    {
        internal bool Matches(string stem, PsxMeshFile file, PsxSpiderManShell shell)
        {
            if (!Stem.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
                file is not { Version: 4, IsSuperModel: true, HasHierarchy: true } ||
                file.Objects.Count != PartCount)
            {
                return false;
            }

            // A row read with the viewer's switch applies only where this build's viewer shows the figure as that type.
            if (ViewerType is { } type && shell.FindViewerRow(Stem)?.Type != type)
            {
                return false;
            }

            foreach (var check in Checks)
            {
                if (!check.Holds(file))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>A part's identity: its name hash when the part is named, else its vertex and face counts.</summary>
    private readonly record struct PartCheck(int Part, string? Name, int Vertices, int Faces)
    {
        internal static PartCheck Named(int part, string name) => new(part, name, 0, 0);

        internal static PartCheck Shape(int part, int vertices, int faces) => new(part, null, vertices, faces);

        internal bool Holds(PsxMeshFile file)
        {
            var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(file, Part);
            if (meshIndex < 0)
            {
                return false;
            }

            if (Name is { } name)
            {
                return meshIndex < file.MeshNameHashes.Length &&
                       file.MeshNameHashes[meshIndex] == QbKey.QbKey.Hash(name);
            }

            var mesh = file.Meshes[meshIndex];
            return mesh.Vertices.Count == Vertices && mesh.Faces.Count == Faces;
        }
    }
}
