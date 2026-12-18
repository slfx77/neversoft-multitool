// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Runs the script that the object of a THPS3 node starts with, until it first waits, to find how it stands when the level
///     begins, in free skate. A question that only a running game can answer gets a no, a choice left to chance takes the first, and
///     a command that changes nothing about how the object stands has no effect. An object takes itself away only when nothing
///     guessed led there.
/// </summary>
/// <remarks>
///     As SLUS-20013 does it: Obj_StickToGround keeps its distances, in feet, on the object and puts it on the ground at once unless
///     the flag off is there (0x1C7960); Obj_SetGroundOffset is in feet unless the flag inches is there (0x1C76F0), and the object is
///     drawn that far along its up axis from where it stands (0x1BEB24). Obj_FollowPathLinked with the path heading on, which it is
///     until Obj_PathHeading Off, and Obj_LookAtNodeLinked turn it toward the next node.
/// </remarks>
internal sealed class Thps3Ps2NodeScript : IQbScriptHost
{
    private const float InchesPerFoot = 12;

    private static readonly uint Off = QbChecksum.HashLower("off");
    private static readonly uint Inches = QbChecksum.HashLower("inches");
    private static readonly uint Anim = QbChecksum.HashLower("Anim");
    private static readonly uint Cycle = QbChecksum.HashLower("Cycle");
    private static readonly uint Above = QbChecksum.HashLower("distAbove");
    private static readonly uint Below = QbChecksum.HashLower("distBelow");

    // Answered no in free skate, as at the level's start.
    private static readonly HashSet<uint> FreeSkate =
    [
        .. new[] { "IsCareerMode", "InMultiplayerGame", "InNetGame", "InSplitScreenGame", "GetGoal" }.Select(QbChecksum.HashLower)
    ];

    private static readonly Dictionary<uint, Func<Thps3Ps2NodeScript, QbScriptParameters, QbScriptParameters, bool>> Commands = Name(new()
    {
        ["wait"] = static (node, _, _) => node.Wait(),
        ["Obj_WaitAnimFinished"] = static (node, _, _) => node.Wait(),
        ["Obj_WaitMove"] = static (node, _, _) => node.Wait(),
        ["Obj_WaitRotate"] = static (node, _, _) => node.Wait(),
        ["Obj_WaitStop"] = static (node, _, _) => node.Wait(),
        ["goto"] = static (node, arguments, _) => node.Continue(arguments.First, arguments),
        ["GotoPreserveParams"] = static (node, arguments, locals) =>
        {
            var parameters = new QbScriptParameters();
            parameters.Append(locals);
            parameters.Append(arguments);
            return node.Continue(arguments.First, parameters);
        },
        ["Obj_PlayAnim"] = static (node, arguments, _) => node.Play(arguments),
        ["Die"] = static (node, _, _) => node.Leave(),
        ["Obj_SetFlag"] = static (node, arguments, _) => node.Mark(arguments, true),
        ["Obj_ClearFlag"] = static (node, arguments, _) => node.Mark(arguments, false),
        ["Obj_FlagSet"] = static (node, arguments, _) => arguments.First is uint flag && node._flags.Contains(flag),
        ["Obj_FlagNotSet"] = static (node, arguments, _) => arguments.First is not uint flag || !node._flags.Contains(flag),
        ["Obj_SetGroundOffset"] = static (node, arguments, _) => node.Raise(arguments),
        ["Obj_StickToGround"] = static (node, arguments, _) => node.Stick(arguments),
        ["Obj_PathHeading"] = static (node, arguments, _) => node.Head(arguments),
        ["Obj_FollowPathLinked"] = static (node, _, _) => node.Turn(node._heading),
        ["Obj_LookAtNodeLinked"] = static (node, _, _) => node.Turn(true)
    });

    private readonly QbScriptSet _scripts;
    private readonly HashSet<uint> _flags = [];
    private readonly List<(float Above, float Below)> _snaps = [];
    private readonly QbScriptRunner _runner;
    private bool _heading = true;
    private bool _facesNext;
    private float _above;
    private float _below;
    private float _offset;
    private uint? _clip;
    private bool _isGone;
    private bool _isGuessed;

    private Thps3Ps2NodeScript(QbScriptSet scripts)
    {
        _scripts = scripts;
        _runner = new QbScriptRunner(this);
    }

    /// <summary>Runs a node's script.</summary>
    /// <param name="scripts">The scripts of the game and the level.</param>
    /// <param name="script">The node's script.</param>
    internal static Start Read(QbScriptSet scripts, uint script)
    {
        var node = new Thps3Ps2NodeScript(scripts);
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

        return new Start(node._facesNext, node._snaps, node._offset, node._clip, node._isGone);
    }

    QbScriptBody? IQbScriptHost.Function(uint name) => _scripts.Function(name, static _ => 0);

    Thps3ProQb.Value? IQbScriptHost.Global(uint name) => _scripts.Global(name);

    bool IQbScriptHost.Asks(uint name)
    {
        if (_scripts.Global(name) is not null)
        {
            return false;
        }

        // Such as whether the skater is near, which depends on where the player goes.
        if (!Commands.ContainsKey(name) && !FreeSkate.Contains(name) && !_scripts.HasFunction(name))
        {
            _isGuessed = true;
        }

        return true;
    }

    bool? IQbScriptHost.Perform(uint command, QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (Commands.TryGetValue(command, out var perform))
        {
            return perform(this, arguments, locals);
        }

        return _scripts.HasFunction(command) ? null : false;
    }

    float IQbScriptHost.Draw() => 0;

    private bool Wait()
    {
        _runner.Stop();
        return true;
    }

    // The script that is running ends, and another one takes its place.
    private bool Continue(object? script, QbScriptParameters arguments)
    {
        if (script is uint name && ((IQbScriptHost)this).Function(name) is { } body)
        {
            _runner.Run(body, arguments);
        }

        _runner.Stop();
        return true;
    }

    // Outside a career the goal items take themselves away at once. After a guessed answer this has no effect.
    private bool Leave()
    {
        if (_isGuessed)
        {
            return false;
        }

        _isGone = true;
        _runner.Stop();
        return true;
    }

    private bool Mark(QbScriptParameters arguments, bool isSet)
    {
        if (arguments.First is uint flag)
        {
            _ = isSet ? _flags.Add(flag) : _flags.Remove(flag);
        }

        return true;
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

    private bool Play(QbScriptParameters arguments)
    {
        if ((arguments.Value(Anim) ?? arguments.First) is uint clip)
        {
            _clip = clip;
            if (arguments.Flags.Contains(Cycle))
            {
                _runner.Stop();
            }
        }

        return true;
    }

    // Without a number the game multiplies the offset it has again.
    private bool Raise(QbScriptParameters arguments)
    {
        var value = Number(arguments.First) ?? _offset;
        _offset = arguments.Flags.Contains(Inches) ? value : value * InchesPerFoot;
        return true;
    }

    private bool Stick(QbScriptParameters arguments)
    {
        _above = Number(arguments.Value(Above)) ?? _above;
        _below = Number(arguments.Value(Below)) ?? _below;
        if (arguments.Flags.Contains(Off))
        {
            return true;
        }

        if (_above == 0 && _below == 0)
        {
            return false;
        }

        _snaps.Add((MathF.Abs(_above) * InchesPerFoot, MathF.Abs(_below) * InchesPerFoot));
        return true;
    }

    private static float? Number(object? value) => value switch
    {
        int number => number,
        float number when float.IsFinite(number) => number,
        _ => null
    };

    private static Dictionary<uint, Func<Thps3Ps2NodeScript, QbScriptParameters, QbScriptParameters, bool>> Name(
        Dictionary<string, Func<Thps3Ps2NodeScript, QbScriptParameters, QbScriptParameters, bool>> commands) =>
        commands.ToDictionary(static command => QbChecksum.HashLower(command.Key), static command => command.Value);

    /// <summary>How the object stands when the level begins.</summary>
    /// <param name="FacesNext">Whether it turns toward the next node that it links to.</param>
    /// <param name="Snaps">Each time it is put on the ground, how far above and below itself it looks, in inches.</param>
    /// <param name="GroundOffset">How far along its up axis it is drawn from where it stands, in inches.</param>
    /// <param name="Clip">The animation it plays, by the name its model loads it under, or null.</param>
    /// <param name="IsGone">Whether it takes itself away.</param>
    internal readonly record struct Start(
        bool FacesNext,
        IReadOnlyList<(float Above, float Below)> Snaps,
        float GroundOffset,
        uint? Clip,
        bool IsGone);
}
