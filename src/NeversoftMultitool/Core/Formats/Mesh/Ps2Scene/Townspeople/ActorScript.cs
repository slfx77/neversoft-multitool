// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>Runs the script that a person or an animal starts with, to find out what they do when a level begins.</summary>
/// <remarks>
///     The script ends where the game would wait for the player. A question that only a running game can answer gets a no, and a
///     command that changes nothing about the pose has no effect.
/// </remarks>
internal sealed class ActorScript : IQbScriptHost
{
    // Some scripts play one animation after another without an end.
    private const int MostWaits = 12;
    private const int MostScripts = 8;

    private static readonly uint Clip = QbChecksum.HashLower("anim");
    private static readonly uint Cycle = QbChecksum.HashLower("cycle");
    private static readonly uint Element = QbChecksum.HashLower("element");
    private static readonly uint Index = QbChecksum.HashLower("index");
    private static readonly Dictionary<uint, Func<ActorScript, QbScriptParameters, QbScriptParameters, bool>> Commands = Name(new()
    {
        ["Obj_PlayAnim"] = static (actor, arguments, _) => actor.Play(arguments),
        ["PlayAnim"] = static (actor, arguments, _) => actor.Play(arguments),
        ["Obj_AnimEquals"] = static (actor, arguments, _) => actor.IsPlaying(arguments),
        ["AnimEquals"] = static (actor, arguments, _) => actor.IsPlaying(arguments),
        ["Obj_WaitAnimFinished"] = static (actor, _, _) => actor.Wait(),
        ["Obj_WaitStop"] = static (actor, _, _) => actor.Wait(),
        ["Obj_WaitMove"] = static (actor, _, _) => actor.Wait(),
        ["wait"] = static (actor, _, _) => actor.Wait(),
        ["goto"] = static (actor, arguments, _) => actor.Continue(arguments.First, arguments),
        ["gotopreserveparams"] = static (actor, arguments, locals) =>
        {
            var parameters = new QbScriptParameters();
            parameters.Append(locals);
            parameters.Append(arguments);
            return actor.Continue(arguments.First, parameters);
        },
        ["Ped_SetLogicState"] = static (actor, arguments, _) => actor.EnterState(arguments),
        ["Obj_SpawnScript"] = static (actor, arguments, _) => actor.RunBeside(arguments),
        ["SetTags"] = static (actor, arguments, _) => actor.Keep(arguments),
        ["GetTags"] = static (actor, _, locals) => actor.Recall(locals),
        ["GetSingleTag"] = static (actor, arguments, locals) => actor.Recall(arguments, locals),
        ["RemoveTags"] = static (actor, arguments, _) => actor.Forget(arguments),
        ["RemoveParameter"] = static (_, arguments, locals) => Remove(arguments, locals),
        ["StructureContains"] = static (actor, arguments, _) =>
            arguments.First is uint name && actor._values.Fields(arguments.Value("structure"))?.Has(name) == true,
        ["IsArray"] = static (actor, arguments, _) => actor._values.Items(arguments.First) is not null,
        ["GetArraySize"] = static (actor, arguments, locals) => actor.Measure(arguments, locals),
        ["CreateIndexArray"] = static (_, arguments, locals) => Number(arguments, locals),
        ["PermuteArray"] = static (actor, arguments, locals) => actor.Shuffle(arguments, locals),
        ["GetRandomArrayElement"] = static (actor, arguments, locals) => actor.DrawElement(arguments, locals),
        ["GetNextArrayElement"] = static (actor, arguments, locals) => actor.NextElement(arguments, locals),
        ["GetRandomValue"] = static (actor, arguments, locals) => actor.DrawNumber(arguments, locals),
        ["Ped_GetGender"] = static (actor, _, locals) =>
        {
            locals.Set("gender", QbChecksum.HashLower(actor._isFemale ? "female" : "male"));
            return true;
        },
        ["Die"] = static (actor, _, _) => actor.Leave(),
        ["Obj_Invisible"] = static (actor, _, _) => actor.Hide(true),
        ["Obj_Visible"] = static (actor, _, _) => actor.Hide(false),
        ["Hide"] = static (actor, _, _) => actor.Hide(true),
        ["Unhide"] = static (actor, _, _) => actor.Hide(false),
        ["SwitchOffAtomic"] = static (actor, arguments, _) => actor.Switch(arguments, isOff: true),
        ["SwitchOnAtomic"] = static (actor, arguments, _) => actor.Switch(arguments, isOff: false),
        ["Obj_ApplyScaling"] = static (actor, arguments, _) => actor.Resize(arguments),
        ["IsAlive"] = static (actor, arguments, _) => arguments.Value("name") is uint name && actor._isThere(name),
        ["ObjectExists"] = static (actor, arguments, _) =>
            (arguments.Value("id") ?? arguments.Value("name")) is uint name && actor._isThere(name)
    });

    private readonly QbScriptSet _scripts;
    private readonly QbScriptValues _values;
    private readonly QbScriptParameters _tags = new();
    private readonly List<Moment> _played = [];
    private readonly HashSet<uint> _switchedOff = [];
    private readonly bool _isFemale;
    private readonly TownLots _lots;
    private readonly Func<uint, bool> _isThere;
    private QbScriptRunner _runner;
    private int _waits;
    private int _running = 1;
    private bool _isGone;
    private bool _isHidden;
    private bool _isSettled;
    private QbScriptParameters? _size;

    private ActorScript(QbScriptSet scripts, bool isFemale, TownLots lots, Func<uint, bool> isThere)
    {
        _scripts = scripts;
        _values = new QbScriptValues(scripts.Global);
        _isFemale = isFemale;
        _isThere = isThere;
        _lots = lots;
        _runner = new QbScriptRunner(this);
    }

    /// <summary>One animation that someone plays.</summary>
    /// <param name="Clip">Its name.</param>
    /// <param name="Hidden">The lists of the skater editor whose parts they do not show meanwhile, such as the board.</param>
    internal readonly record struct Moment(uint Clip, IReadOnlyList<uint> Hidden);

    /// <summary>What someone does when a level begins.</summary>
    /// <param name="Moments">The animations they play before anything happens. Only one when they stay with it.</param>
    /// <param name="IsThere">Whether the script leaves them in the level for everyone to see.</param>
    /// <param name="Size">The fields of the size the script gives them, or null.</param>
    /// <param name="Problem">Why the script could not be followed to its end, or null.</param>
    internal sealed record Opening(IReadOnlyList<Moment> Moments, bool IsThere, QbScriptParameters? Size, string? Problem);

    /// <summary>Follows the script of someone.</summary>
    /// <param name="scripts">The scripts of the game and the level.</param>
    /// <param name="script">The script they start with.</param>
    /// <param name="isFemale">What the scripts learn when they ask.</param>
    /// <param name="lots">Decides what the script leaves to chance.</param>
    /// <param name="isThere">Whether something of a name is in the level.</param>
    internal static Opening Follow(QbScriptSet scripts, uint script, bool isFemale, TownLots lots, Func<uint, bool> isThere)
    {
        var actor = new ActorScript(scripts, isFemale, lots, isThere);
        string? problem = null;
        try
        {
            if (((IQbScriptHost)actor).Function(script) is { } body)
            {
                actor._runner.Run(body);
            }
            else
            {
                problem = "The script is not there.";
            }
        }
        catch (InvalidDataException failure)
        {
            problem = failure.Message;
        }

        return new Opening(actor._isSettled ? [actor._played[^1]] : actor._played, !actor._isGone && !actor._isHidden, actor._size, problem);
    }

    QbScriptBody? IQbScriptHost.Function(uint name) => _scripts.Function(name, Choose);

    Thps3ProQb.Value? IQbScriptHost.Global(uint name) => _scripts.Global(name);

    bool IQbScriptHost.Asks(uint name) => _scripts.Global(name) is null;

    bool? IQbScriptHost.Perform(uint command, QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (Commands.TryGetValue(command, out var perform))
        {
            return perform(this, arguments, locals);
        }

        return _scripts.HasFunction(command) ? null : false;
    }

    /// <summary>The next lot, from zero up to one.</summary>
    public float Draw() => _lots.Draw();

    private int Choose(IReadOnlyList<QbRandomChoices.Choice> choices)
    {
        var lot = Draw() * choices.Sum(static choice => choice.Weight);
        for (var i = 0; i < choices.Count; i++)
        {
            lot -= choices[i].Weight;
            if (lot < 0)
            {
                return i;
            }
        }

        return choices.Count - 1;
    }

    private bool Play(QbScriptParameters arguments)
    {
        if ((arguments.Value(Clip) ?? arguments.First) is uint clip)
        {
            _played.Add(new Moment(clip, [.. _switchedOff]));
            if (arguments.Flags.Contains(Cycle))
            {
                _isSettled = true;
                _runner.Stop();
            }
        }

        return true;
    }

    private bool IsPlaying(QbScriptParameters arguments) => _played.Count > 0 &&
        (_values.Items(arguments.First)?.Contains(_played[^1].Clip) ?? Equals(arguments.First, _played[^1].Clip));

    private bool Wait()
    {
        if (++_waits >= MostWaits)
        {
            _runner.Stop();
        }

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

    // Underground 2 keeps the script of every state in a table. The state of the earlier games only concerns the engine.
    private bool EnterState(QbScriptParameters arguments)
    {
        var table = _values.Fields(arguments.Value("table") ?? QbChecksum.HashLower("Ped_StateLogic_Table"));
        return table is null || arguments.First is not uint state ||
               Continue(_values.Fields(table.Value(state))?.Value("script_ped_state"), new QbScriptParameters());
    }

    private bool RunBeside(QbScriptParameters arguments)
    {
        if (arguments.First is not uint name || ((IQbScriptHost)this).Function(name) is not { } body || _running >= MostScripts)
        {
            return true;
        }

        var (runner, waits) = (_runner, _waits);
        _runner = new QbScriptRunner(this);
        _running++;
        _runner.Run(body, _values.Fields(arguments.Value("params")));
        (_runner, _waits) = (runner, waits);
        if (_isSettled || _isGone)
        {
            _runner.Stop();
        }

        return true;
    }

    private bool Keep(QbScriptParameters arguments)
    {
        _tags.Append(arguments);
        return true;
    }

    private bool Recall(QbScriptParameters locals)
    {
        locals.Append(_tags);
        return true;
    }

    private bool Recall(QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (arguments.First is not uint name || !_tags.Has(name))
        {
            return false;
        }

        if (_tags.Value(name) is { } value)
        {
            locals.Set(name, value);
        }

        return true;
    }

    private bool Forget(QbScriptParameters arguments)
    {
        foreach (var name in (_values.Items(arguments.Value("tags")) ?? [arguments.First]).OfType<uint>())
        {
            _tags.Remove(name);
        }

        return true;
    }

    private static bool Remove(QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (arguments.First is uint name)
        {
            locals.Remove(name);
        }

        return true;
    }

    private bool Measure(QbScriptParameters arguments, QbScriptParameters locals)
    {
        locals.Set("array_size", _values.Items(arguments.First)?.Count ?? 0);
        return true;
    }

    private static bool Number(QbScriptParameters arguments, QbScriptParameters locals)
    {
        locals.Set("index_array", new QbStructBuffer.Array
        {
            Elements = [.. Enumerable.Range(0, arguments.First as int? ?? 0).Cast<object?>()]
        });
        return true;
    }

    private bool Shuffle(QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (_values.Items(arguments.Value("array")) is not { } items || arguments.Value("NewArrayName") is not uint name)
        {
            return false;
        }

        var shuffled = new List<object?>(items);
        for (var i = shuffled.Count - 1; i > 0; i--)
        {
            var other = (int)(Draw() * (i + 1));
            (shuffled[i], shuffled[other]) = (shuffled[other], shuffled[i]);
        }

        locals.Set(name, new QbStructBuffer.Array { Elements = shuffled });
        return true;
    }

    private bool DrawElement(QbScriptParameters arguments, QbScriptParameters locals) =>
        _values.Items(arguments.First) is { Count: > 0 } items && Hand(items, (int)(Draw() * items.Count), locals);

    private bool NextElement(QbScriptParameters arguments, QbScriptParameters locals)
    {
        var index = locals.Value(Index) is int before ? before + 1 : 0;
        return Hand(_values.Items(arguments.First) ?? [], index, locals);
    }

    private static bool Hand(IReadOnlyList<object?> items, int index, QbScriptParameters locals)
    {
        locals.Remove(Index);
        locals.Remove(Element);
        if (index >= items.Count || items[index] is not { } item)
        {
            return false;
        }

        locals.Set(Index, index);
        locals.Set(Element, item);
        return true;
    }

    private bool DrawNumber(QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (arguments.Value("name") is uint name && Single(arguments.Value("a")) is { } least && Single(arguments.Value("b")) is { } most)
        {
            var isWhole = arguments.Flags.Contains(QbChecksum.HashLower("integer"));
            var drawn = least + ((most - least + (isWhole ? 1 : 0)) * Draw());
            locals.Set(name, isWhole ? (int)drawn : drawn);
        }

        return true;
    }

    private static float? Single(object? value) => value switch
    {
        float number => number,
        int number => number,
        _ => null
    };

    private bool Leave()
    {
        _isGone = true;
        _runner.Stop();
        return true;
    }

    private bool Switch(QbScriptParameters arguments, bool isOff)
    {
        if (arguments.First is uint part)
        {
            _ = isOff ? _switchedOff.Add(part) : _switchedOff.Remove(part);
        }

        return true;
    }

    private bool Resize(QbScriptParameters arguments)
    {
        _size = arguments;
        return true;
    }

    private bool Hide(bool isHidden)
    {
        _isHidden = isHidden;
        return true;
    }

    private static Dictionary<uint, Func<ActorScript, QbScriptParameters, QbScriptParameters, bool>> Name(
        Dictionary<string, Func<ActorScript, QbScriptParameters, QbScriptParameters, bool>> commands) =>
        commands.ToDictionary(static command => QbChecksum.HashLower(command.Key), static command => command.Value);
}
