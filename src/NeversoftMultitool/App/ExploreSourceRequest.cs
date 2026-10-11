// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool;

/// <summary>Captures NMT's existing folder-versus-archive policy for one admitted source action.</summary>
/// <param name="Path">The physical path selected by the caller's unchanged picker filters.</param>
/// <param name="Archive">Whether NMT's existing archive factory should interpret the path.</param>
internal readonly record struct ExploreSourceRequest(string Path, bool Archive);
