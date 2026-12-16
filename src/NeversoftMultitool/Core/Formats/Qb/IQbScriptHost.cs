// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>What stands in for the game while <see cref="QbScriptRunner" /> runs one of its scripts.</summary>
internal interface IQbScriptHost
{
    /// <summary>Finds a script function, or returns null.</summary>
    QbScriptBody? Function(uint name);

    /// <summary>Finds a value the scripts define outside of functions, or returns null.</summary>
    Thps3ProQb.Value? Global(uint name);

    /// <summary>Whether a name in a condition is a question to the game and not a value.</summary>
    bool Asks(uint name);

    /// <summary>Runs one of the game's own commands.</summary>
    /// <param name="command">Its name.</param>
    /// <param name="arguments">What it is called with.</param>
    /// <param name="locals">The caller's parameters, which the command can change.</param>
    /// <returns>Its answer, or null when this host does not offer the command.</returns>
    bool? Perform(uint command, QbScriptParameters arguments, QbScriptParameters locals);

    /// <summary>A number from 0 up to 1 for a script that draws lots.</summary>
    float Draw();
}
