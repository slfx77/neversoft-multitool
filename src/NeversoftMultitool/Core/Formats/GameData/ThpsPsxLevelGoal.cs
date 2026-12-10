// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One of the ten career goal records a THPS2 or THPS3 park row holds, as the executable stores it.</summary>
/// <param name="Index">The record's position in the row, 0 to 9, the order the goal screen lists them in.</param>
/// <param name="Text">
///     The goal as the goal screen prints it, such as "Collect S-K-A-T-E"; empty for the unused records of a park
///     without goals.
/// </param>
/// <param name="Kind">The record's first word, shared by goals of one sort (score goals: 0); not interpreted.</param>
/// <param name="Parameter">The record's second word, such as a score, a count or a checksum; not interpreted.</param>
/// <param name="ParameterName">The text the record's third word points to, such as "BARRELS"; null for 0.</param>
/// <param name="Cash">
///     The record's fourth word, which the THPS2 goal screen prints after the goal through "$%d"; null for THPS3,
///     whose goal screen does not print it.
/// </param>
internal sealed record ThpsPsxLevelGoal(int Index, string Text, uint Kind, uint Parameter, string? ParameterName,
    int? Cash);
