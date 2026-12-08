// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Whether a build runs one kind of surface effect, colour pulses or texture wibbles, on a file, as far as its
///     executable was read (<see cref="PsxSurfaceEffectRegions" />).
/// </summary>
internal enum PsxSurfaceEffectRun
{
    /// <summary>The build passes the region the file is loaded into to the routine.</summary>
    Runs,

    /// <summary>
    ///     Every call to the routine was read and none passes the file's region, so the game shows the file as stored.
    /// </summary>
    NeverRuns,

    /// <summary>Whether the build passes the file's region to the routine was not read.</summary>
    NotRead
}
