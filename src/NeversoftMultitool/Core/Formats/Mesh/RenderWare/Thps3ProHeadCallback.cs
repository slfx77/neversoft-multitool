using NeversoftMultitool.Core.Formats.Qb;
using static NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Reads the straight-line skin-tone callbacks authored on THPS3's pro head options.</summary>
internal sealed record Thps3ProHeadCallback(Thps3ProHsv Color, bool ResetsScale, IReadOnlyList<Thps3ProTextureSwap> Swaps)
{
    internal static Thps3ProHeadCallback? Read(Thps3ProQb[] scripts, string target)
    {
        if (Find(scripts, QbChecksum.HashLower(target)) is not { } body) return null;
        string? imageDirectory = null;
        var tokens = body.Span;
        // The AddMaleProHead and AddFemaleProHead wrappers pass one literal image_dir to their skin-tone script.
        if (tokens.Length == 4 && tokens[0].Type == QbTokenType.Name && Assigns(tokens, 1, "image_dir", QbTokenType.String))
        {
            imageDirectory = tokens[3].StringValue;
            if (Find(scripts, tokens[0].NameChecksum) is not { } nested) return null;
            tokens = nested.Span;
        }

        if (tokens.Length < 10 || !Named(tokens[0], "SetSkaterHSV") || !Assigns(tokens, 1, "h", QbTokenType.Integer) ||
            !Assigns(tokens, 4, "s", QbTokenType.Integer) || !Assigns(tokens, 7, "v", QbTokenType.Integer)) return null;
        var color = new Thps3ProHsv(tokens[3].IntValue, tokens[6].IntValue, tokens[9].IntValue);
        tokens = tokens[10..];
        var resetsScale = !tokens.IsEmpty && Named(tokens[0], "apply_normal_mode");
        if (resetsScale)
        {
            if (Find(scripts, tokens[0].NameChecksum) is not { } normal || !IsUnitScaleReset(normal.Span)) return null;
            tokens = tokens[1..];
        }

        var swaps = new List<Thps3ProTextureSwap>();
        while (!tokens.IsEmpty)
        {
            if (tokens.Length < 10 || !Named(tokens[0], "ReplaceSkinTexture") ||
                !Assigns(tokens, 1, "replace", QbTokenType.String) || !Assigns(tokens, 4, "with", QbTokenType.String)) return null;
            var original = tokens[3].StringValue;
            var image = tokens[6].StringValue;
            string? directory;
            if (Assigns(tokens, 7, "image_dir", QbTokenType.String))
            {
                directory = tokens[9].StringValue;
                tokens = tokens[10..];
            }
            else if (tokens.Length >= 11 && Assigns(tokens, 7, "image_dir", QbTokenType.Arg) && Named(tokens[10], "image_dir"))
            {
                directory = imageDirectory;
                tokens = tokens[11..];
            }
            else return null;
            if (directory is null || original is null || image is null) return null;
            swaps.Add(new Thps3ProTextureSwap(directory, original, image));
        }
        return new Thps3ProHeadCallback(color, resetsScale, swaps.AsReadOnly());
    }

    internal static bool IsUnitScaleReset(ReadOnlySpan<QbToken> body) => body.Length == 13 &&
        Named(body[0], "resetscale") && Named(body[1], "setobjectscale") && body[2].Type == QbTokenType.StartStruct &&
        UnitScale(body, 3, "x") && UnitScale(body, 6, "y") && UnitScale(body, 9, "z") && body[12].Type == QbTokenType.EndStruct;

    private static bool UnitScale(ReadOnlySpan<QbToken> body, int start, string axis) =>
        Assigns(body, start, axis, QbTokenType.Integer) && body[start + 2].IntValue == 1 ||
        Assigns(body, start, axis, QbTokenType.Float) && body[start + 2].FloatValue == 1;

    private static ReadOnlyMemory<QbToken>? Find(Thps3ProQb[] scripts, uint key)
    {
        ReadOnlyMemory<QbToken>? found = null;
        foreach (var script in scripts)
        {
            if (script.Function(key) is not { } candidate) continue;
            if (found.HasValue) throw script.Bad("The selected scripts both define the requested head callback.");
            found = candidate;
        }
        return found;
    }
}
