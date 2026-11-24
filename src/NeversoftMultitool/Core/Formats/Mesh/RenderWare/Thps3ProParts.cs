using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using QbValue = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Script-named inputs for the selected appearance. These are paths within the game's packages.</summary>
internal sealed record Thps3ProAppearanceSources(string? BaseMesh, IReadOnlyList<Thps3ProPart> Parts,
    IReadOnlyList<string> DeckMenuPackages);

/// <summary>One selected option. A matched option can intentionally retain the base head, board or shoes.</summary>
internal sealed record Thps3ProPart(string Slot, string Description, bool Matched, string? Mesh,
    string? TargetScript, string? TextureArgument, IReadOnlyList<Thps3ProTextureSwap> TextureReplacements)
{
    internal bool CallbackResolved { get; init; }
    internal Thps3ProHsv? SkinColor { get; init; }
    internal bool ResetsScale { get; init; }
}

internal sealed record Thps3ProHsv(int Hue, int Saturation, int Value);

/// <summary>Replaces the named original skin texture with a texture from the given game directory.</summary>
internal sealed record Thps3ProTextureSwap(string ImageDirectory, string Replace, string With);

/// <summary>Resolves authored CAS selections within one installation's supplied option and callback scripts.</summary>
internal sealed class Thps3ProParts
{
    private readonly Thps3ProQb[] _scripts;

    internal Thps3ProQb ScalingScript => _scripts.SingleOrDefault(script =>
        script.FileName.Equals("scaling.qb", StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("The outfit needs its original scaling.qb.");

    internal static Thps3ProParts ReadBeside(AssetSource profileScript, CancellationToken token,
        Action<string, byte[]>? observe = null)
    {
        string[] names = ["iniskater.qb", "iniskater_f.qb", "iniskater_secret.qb", "iniskater_shared.qb",
            "iniskater_team.qb", "boardselect.qb", "cas.qb", "scaling.qb"];
        var scripts = new List<QbFile>();
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            if (profileScript.TryReadRelativeCompanion(name) is { } bytes)
            {
                observe?.Invoke("scripts/" + name, bytes);
                var source = new BufferedAssetSource(name, name, bytes);
                scripts.Add(ScriptAssetParser.ParseQb(source, token));
            }
        }
        return new Thps3ProParts(scripts, token);
    }

    /// <param name="scripts">The selected install's iniskater variant, shared options, boardselect and cas scripts.</param>
    /// <param name="token">Cancels construction of the reusable per-script indexes.</param>
    internal Thps3ProParts(IEnumerable<QbFile> scripts, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        _scripts = scripts.Select(script => new Thps3ProQb(script, token)).ToArray();
    }

    /// <summary>Returns literal mesh/texture choices. Other target scripts retain their names for inspection.</summary>
    internal Thps3ProAppearanceSources Resolve(Thps3ProProfile profile, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var baseMesh = FindGlobal(QbChecksum.HashLower(profile.Body.BaseMeshKey))?.Text;
        var options = FindGlobal(QbChecksum.HashLower(profile.Body.OptionSet));
        var parts = new List<Thps3ProPart>(profile.Appearance.Count);
        foreach (var selection in profile.Appearance)
        {
            token.ThrowIfCancellationRequested();
            var values = options?.Field(selection.Slot);
            if (values is { Kind: QbTokenType.Name } alias) values = FindGlobal(alias.Key);
            parts.Add(ResolveSelection(selection, values));
        }
        return new Thps3ProAppearanceSources(baseMesh, parts.AsReadOnly(), DeckMenuPackages(profile.Id));
    }

    // DeckMenuInfo identifies the package offered to this profile in the board selector.
    // A saved player can choose another deck; this is not a reconstruction of save state.
    private IReadOnlyList<string> DeckMenuPackages(string id)
    {
        if (FindGlobal(QbChecksum.HashLower("DeckMenuInfo")) is not { Kind: QbTokenType.StartArray } menus) return [];
        var key = QbChecksum.HashLower(id);
        var packages = new List<string>();
        foreach (var menu in menus.Elements())
        {
            if (menu.Kind == QbTokenType.StartStruct &&
                menu.Field("CanBeUsedBy") is { Kind: QbTokenType.StartArray } allowed &&
                allowed.Elements().Any(user => user.Kind == QbTokenType.Name && user.Key == key) &&
                menu.Field("PreName") is { } package)
            {
                packages.Add(package.Text);
            }
        }
        return packages.AsReadOnly();
    }

    private QbValue? FindGlobal(uint key)
    {
        QbValue? value = null;
        foreach (var script in _scripts)
        {
            if (script.Global(key) is not { } next) continue;
            if (value is not null) throw script.Bad("The selected scripts both define the requested option.");
            value = next;
        }
        return value;
    }

    private Thps3ProPart ResolveSelection(Thps3ProSelection selection, QbValue? values)
    {
        QbValue? match = null;
        if (values is { Kind: QbTokenType.StartArray } array)
        {
            foreach (var option in array.Elements())
            {
                if (option.Kind != QbTokenType.StartStruct || !string.Equals(option.Field("desc")?.Text,
                    selection.Description, StringComparison.OrdinalIgnoreCase)) continue;
                if (match.HasValue) throw option.Source.Bad($"Ambiguous '{selection.Description}' in '{selection.Slot}'.");
                match = option;
            }
        }
        if (match is not { } chosen)
            return new Thps3ProPart(selection.Slot, selection.Description, false, null, null, null, []);

        var replacements = new List<Thps3ProTextureSwap>();
        var target = chosen.Field("target")?.Text;
        var texture = chosen.Field("texture");
        var argument = texture is { Kind: QbTokenType.String or QbTokenType.LocalString } text ? text.Text : null;
        if (texture is { Kind: QbTokenType.StartStruct } direct) replacements.Add(ReadSwap(direct));
        if (chosen.Field("textures") is { } textures)
            replacements.AddRange(textures.Elements().Select(ReadSwap));
        var callbackResolved = false;
        Thps3ProHeadCallback? head = null;
        if (argument != null && target != null)
        {
            foreach (var script in _scripts)
                if (script.ReadReplacement(target, argument) is { } swap)
                {
                    if (callbackResolved) throw script.Bad($"Ambiguous callback '{target}'.");
                    replacements.Add(swap);
                    callbackResolved = true;
                }
        }
        else if (target is not null && selection.Slot.Equals("head", StringComparison.OrdinalIgnoreCase))
        {
            head = Thps3ProHeadCallback.Read(_scripts, target);
            if (head != null)
            {
                callbackResolved = true;
                replacements.AddRange(head.Swaps);
            }
        }
        return new Thps3ProPart(selection.Slot, selection.Description, true, chosen.Field("mesh")?.Text,
            target, argument, replacements.AsReadOnly())
        {
            CallbackResolved = callbackResolved, SkinColor = head?.Color, ResetsScale = head?.ResetsScale == true
        };
    }

    private static Thps3ProTextureSwap ReadSwap(QbValue value) =>
        new(value.Require("image_dir").Text, value.Require("replace").Text, value.Require("with").Text);
}
