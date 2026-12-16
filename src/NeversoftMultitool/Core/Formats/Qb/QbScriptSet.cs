// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Several script files of a game that use each other's functions and values.</summary>
internal sealed class QbScriptSet
{
    private readonly Dictionary<uint, Thps3ProQb> _functions = [];
    private readonly Dictionary<uint, Thps3ProQb> _globals = [];

    /// <summary>Puts files together.</summary>
    /// <param name="files">The files. A name that several define has the meaning of the first one.</param>
    internal QbScriptSet(IEnumerable<Thps3ProQb> files)
    {
        foreach (var file in files)
        {
            foreach (var name in file.FunctionNames)
            {
                _functions.TryAdd(name, file);
            }

            foreach (var name in file.GlobalNames)
            {
                _globals.TryAdd(name, file);
            }
        }
    }

    /// <summary>Finds a value that is defined outside of functions, or returns null.</summary>
    internal Thps3ProQb.Value? Global(uint name) => _globals.TryGetValue(name, out var file) ? file.Global(name) : null;

    /// <summary>Whether a file defines the function.</summary>
    internal bool HasFunction(uint name) => _functions.ContainsKey(name);

    /// <summary>Reads a function for one run, or returns null when no file defines it.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="choose">Makes the function's random choices.</param>
    internal QbScriptBody? Function(uint name, Func<IReadOnlyList<QbRandomChoices.Choice>, int> choose) =>
        _functions.TryGetValue(name, out var file) ? file.Lines(name, choose) : null;
}
