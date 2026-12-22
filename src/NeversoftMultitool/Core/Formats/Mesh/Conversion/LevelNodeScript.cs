// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Runs the script that a car or a person of THPS4, Underground, Underground 2 or American Wasteland starts with, until it first
///     waits, to find whether it turns toward the node it is linked to. A link alone does not say so: one who is told to stand
///     keeps the direction of the node.
/// </summary>
/// <remarks>
///     Cars call Obj_FollowPathLinked, as do the walkers of THPS4 when their tag is_moving_ped is 1. From Underground on walkers
///     call Ped_InitPath, which sets the direction at once to the way from the node to its first link (PedLogicComponent.cpp,
///     "turn the ped to face the right direction"). Those of Underground first play the step from standing to walking, so the end
///     of an animation is not a wait here. What only a running game can answer gets a no.
/// </remarks>
internal sealed class LevelNodeScript : IQbScriptHost
{
    /// <summary>The files, below the game's scripts, with what the scripts of the nodes call.</summary>
    internal static readonly string[] SharedScripts =
    [
        "sk4_pedscripts.qb", "sk4_pedtalking.qb", "sk4_pedanim.qb", "sk4_pedcollision.qb", "sk3_pedscripts.qb", "sk4_scripts.qb",
        "sk4_pedskaterai.qb", "cpf_scripts.qb"
    ];

    private static readonly uint Off = QbChecksum.HashLower("off");

    private static readonly Dictionary<uint, Func<LevelNodeScript, QbScriptParameters, QbScriptParameters, bool>> Commands =
        new Dictionary<string, Func<LevelNodeScript, QbScriptParameters, QbScriptParameters, bool>>
        {
            ["wait"] = static (node, _, _) => node.Stop(),
            ["Obj_WaitMove"] = static (node, _, _) => node.Stop(),
            ["Obj_WaitRotate"] = static (node, _, _) => node.Stop(),
            ["Obj_WaitStop"] = static (node, _, _) => node.Stop(),
            ["Die"] = static (node, _, _) => node.Stop(),
            ["goto"] = static (node, arguments, _) => node.Continue(arguments),
            ["SetTags"] = static (node, arguments, _) => Copy(arguments, node._tags),
            ["GetTags"] = static (node, _, locals) => Copy(node._tags, locals),
            ["Obj_PathHeading"] = static (node, arguments, _) => node.Head(arguments),
            ["Obj_FollowPathLinked"] = static (node, _, _) => node.Turn(node._heading),
            ["Obj_LookAtNodeLinked"] = static (node, _, _) => node.Turn(true),
            ["Ped_InitPath"] = static (node, _, _) => node.Turn(true)
        }.ToDictionary(static command => QbChecksum.HashLower(command.Key), static command => command.Value);

    private readonly QbScriptSet _scripts;
    private readonly QbScriptRunner _runner;
    private readonly QbScriptParameters _tags = new();
    private bool _heading = true;
    private bool _facesNext;

    private LevelNodeScript(QbScriptSet scripts)
    {
        _scripts = scripts;
        _runner = new QbScriptRunner(this);
    }

    /// <summary>Whether what starts with a script turns toward the node it is linked to first.</summary>
    /// <param name="scripts">The scripts of the level and the game.</param>
    /// <param name="script">The script.</param>
    internal static bool FacesNext(QbScriptSet scripts, uint script)
    {
        var node = new LevelNodeScript(scripts);
        try
        {
            if (((IQbScriptHost)node).Function(script) is { } body)
            {
                node._runner.Run(body);
            }
        }
        catch (InvalidDataException)
        {
            // What the script did before it went where this cannot follow still holds.
        }

        return node._facesNext;
    }

    /// <summary>The turn from a node toward another one, or null when the other is straight above or in the same place.</summary>
    internal static Quaternion? Toward(Vector3 from, Vector3 to) =>
        new Vector2(to.X - from.X, to.Z - from.Z) is var way && way.LengthSquared() > 1
            ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(way.X, way.Y))
            : null;

    QbScriptBody? IQbScriptHost.Function(uint name) => _scripts.Function(name, static _ => 0);

    Thps3ProQb.Value? IQbScriptHost.Global(uint name) => _scripts.Global(name);

    bool IQbScriptHost.Asks(uint name) => _scripts.Global(name) is null;

    bool? IQbScriptHost.Perform(uint command, QbScriptParameters arguments, QbScriptParameters locals) =>
        Commands.TryGetValue(command, out var perform) ? perform(this, arguments, locals)
        : _scripts.HasFunction(command) ? null
        : false;

    float IQbScriptHost.Draw() => 0;

    private static bool Copy(QbScriptParameters from, QbScriptParameters to)
    {
        to.Append(from);
        return true;
    }

    private bool Stop()
    {
        _runner.Stop();
        return true;
    }

    // The script that is running ends, and another one takes its place.
    private bool Continue(QbScriptParameters arguments)
    {
        if (arguments.First is uint name && ((IQbScriptHost)this).Function(name) is { } body)
        {
            _runner.Run(body, arguments);
        }

        return Stop();
    }

    private bool Head(QbScriptParameters arguments)
    {
        _heading = !arguments.Flags.Contains(Off);
        return true;
    }

    private bool Turn(bool toward)
    {
        _facesNext |= toward;
        return true;
    }
}
