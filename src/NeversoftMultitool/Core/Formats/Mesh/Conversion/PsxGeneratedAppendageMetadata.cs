// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Which part of a rebuilt spline appendage a primitive holds.</summary>
internal enum PsxGeneratedAppendagePart
{
    /// <summary>The tube NMT sweeps along a spline controller chain.</summary>
    Tube,

    /// <summary>A tip kit from a companion file, placed by NMT at the end of each chain.</summary>
    TipKit
}

/// <summary>
///     Marks geometry NMT rebuilds for a figure whose limbs the game builds at run time: the spline tubes of Doctor
///     Octopus's tentacles and Scorpion's tail, and the tip kits placed along them. The model file does not carry it,
///     and the tube is NMT's own construction (<see cref="PsxSplineAppendageGeometry" />), so the native view leaves
///     it out and names it (owner, December 8, 2026). The GLB writer keeps it, in primitives of its own.
/// </summary>
/// <param name="Part">Which rebuilt part the primitive holds.</param>
internal sealed record PsxGeneratedAppendageMetadata(PsxGeneratedAppendagePart Part)
    : NativeRenderMetadata("psx-generated-appendage")
{
    /// <summary>The name the native view's Not drawn list gives the part.</summary>
    internal string NotDrawnName => Part == PsxGeneratedAppendagePart.Tube
        ? "Spline appendage tubes (the game builds them at run time; not drawn)"
        : "Tips placed along the spline appendages (placed at run time by the game; not drawn)";
}
