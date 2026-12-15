// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The parts, pictures and colours a skater is built from.</summary>
/// <remarks>THUG source, <c>create_model_from_appearance</c> in casutils.q and Gfx/ModelBuilder.cpp.</remarks>
internal sealed class ThugSkaterRecipe
{
    private const int MeshesPerPart = 5;
    private const int PicturesPerPart = 7;

    private static readonly uint Everywhere = QbChecksum.HashLower("all");
    private static readonly uint PlayersGraphic = QbChecksum.HashLower("createdgraphic");
    private static readonly uint Body = QbChecksum.HashLower("body");
    private static readonly uint[] Heads = [QbChecksum.HashLower("skater_m_head"), QbChecksum.HashLower("skater_f_head")];

    private readonly List<Part> _parts = [];
    private readonly List<Picture> _pictures = [];
    private readonly List<Logo> _logos = [];
    private readonly List<Paint> _paints = [];
    private readonly Dictionary<(uint Material, int Pass), Matrix3x2> _placements = [];

    /// <summary>One model file.</summary>
    /// <param name="Slot">The list it was chosen in.</param>
    /// <param name="Mesh">The file, as the scripts spell it.</param>
    /// <param name="ColoursByLayer">Whether a colour goes to the layers it names instead of to the whole part.</param>
    internal sealed record Part(uint Slot, string Mesh, bool ColoursByLayer);

    /// <summary>A picture that takes the place of one in a part.</summary>
    /// <param name="Old">The part's picture, as the scripts spell it.</param>
    /// <param name="New">The file of the new one.</param>
    internal sealed record Picture(uint Target, string Old, string New);

    /// <summary>A place the player's own graphic goes to.</summary>
    /// <param name="Old">The part's picture that it replaces, as the scripts spell it.</param>
    /// <param name="Template">A picture of the size the new one gets.</param>
    /// <param name="Board">The picture of the board the graphic is printed on, or null.</param>
    /// <param name="Scale">The share of the width and the height that the graphic fills.</param>
    /// <param name="IsTurned">Whether the graphic is turned to the right by a quarter.</param>
    internal sealed record Logo(uint Target, string Old, string Template, string? Board, Vector2 Scale, bool IsTurned);

    private sealed record Paint(uint Slot, Vector3? Colour, HashSet<(uint Material, int Pass)> Layers);

    private ThugSkaterRecipe()
    {
    }

    internal IReadOnlyList<Part> Parts => _parts;

    /// <summary>Works out what a skater is built from.</summary>
    /// <param name="scripts">The game's scripts.</param>
    /// <param name="appearance">The skater, after the outfit rules have run.</param>
    internal static ThugSkaterRecipe Create(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        var recipe = new ThugSkaterRecipe();
        foreach (var slot in scripts.Slots)
        {
            var name = slot.Name("part");
            var option = scripts.Option(name, appearance);
            if (option is not null)
            {
                recipe.AddPart(name, option);
                recipe.AddPictures(name, option);
                recipe.AddLogo(name, option);
            }

            if (appearance.Slot(name) is { } choice)
            {
                recipe.AddPaint(slot, choice, option);
            }
        }

        foreach (var layer in scripts.Layers)
        {
            if (appearance.Slot(layer.Name("part")) is { } choice && choice.Value("use_default_uv") is 0)
            {
                recipe._placements[(layer.Name("material"), layer.Value("pass") as int? ?? 0)] = Placement(choice);
            }
        }

        return recipe;
    }

    /// <summary>The pictures that go into a part, in the order they are put there.</summary>
    internal IEnumerable<Picture> PicturesFor(Part part) =>
        _pictures.Where(picture => picture.Target == part.Slot || picture.Target == Everywhere);

    /// <summary>The places in a part that the player's own graphic goes to.</summary>
    internal IEnumerable<Logo> LogosFor(Part part) =>
        _logos.Where(logo => logo.Target == part.Slot || logo.Target == Everywhere);

    /// <summary>The factors a layer's colours are multiplied with, or null when it keeps its own.</summary>
    internal Vector3? Colour(Part part, uint material, int pass)
    {
        Vector3? colour = null;
        foreach (var paint in _paints)
        {
            // Underground gives the body the colour of the head. Underground 2 has written it there before.
            var reached = part.ColoursByLayer
                ? paint.Layers.Contains((material, pass))
                : paint.Slot == part.Slot || (part.Slot == Body && Heads.Contains(paint.Slot));
            if (reached)
            {
                colour = paint.Colour;
            }
        }

        return colour;
    }

    /// <summary>How the player moved a layer's picture, as a change of its texture coordinates, or null.</summary>
    internal Matrix3x2? Placement(uint material, int pass) =>
        _placements.TryGetValue((material, pass), out var placement) ? placement : null;

    private void AddPart(uint slot, ThugSkaterOption option)
    {
        for (var i = 0; i < MeshesPerPart; i++)
        {
            if (option.Text("mesh" + Suffix(i)) is { Length: > 0 } mesh)
            {
                _parts.Add(new Part(slot, mesh, option.Integer("multicolor") is not (null or 0)));
            }
        }
    }

    private void AddPictures(uint slot, ThugSkaterOption option)
    {
        for (var i = 0; i < PicturesPerPart; i++)
        {
            if (option.Text("replace" + Suffix(i)) is { } old && option.Text("with" + Suffix(i)) is { } with)
            {
                _pictures.Add(new Picture(option.Name("in" + Suffix(i)) ?? slot, old, with));
            }
        }
    }

    private void AddLogo(uint slot, ThugSkaterOption option)
    {
        if (option.Name("desc_id") == PlayersGraphic && option.Text("logo_texture") is { } old
            && option.Text("temp_texture") is { } template && option.Number("x_scale") is { } across
            && option.Number("y_scale") is { } down)
        {
            _logos.Add(new Logo(option.Name("in") ?? slot, old, template,
                option.Integer("is_deck") is null ? null : option.Text("base_texture"), new Vector2(across, down),
                option.Integer("rotate") is not null));
        }
    }

    private void AddPaint(QbScriptParameters slot, QbScriptParameters choice, ThugSkaterOption? option)
    {
        var own = choice.Value("use_default_hsv") is 0;
        var hsv = own
            ? (choice.Value("h") as int?, choice.Value("s") as int?, choice.Value("v") as int?)
            : (option?.Integer("default_h"), option?.Integer("default_s"), option?.Integer("default_v"));
        Vector3? colour = null;
        if (hsv is ({ } hue, { } saturation, { } value))
        {
            var rgb = NeversoftHsv.ToRgb(hue, saturation / 100f, value / 100f);
            // The console multiplies with a byte of which 128 leaves the picture as it is, so a colour can also brighten.
            colour = new Vector3(Factor(rgb.X), Factor(rgb.Y), Factor(rgb.Z));
        }
        else if (own)
        {
            return;
        }

        _paints.Add(new Paint(slot.Name("part"), colour, [.. LayersOf(slot)]));
    }

    private static IEnumerable<(uint, int)> LayersOf(QbScriptParameters slot)
    {
        if (slot.Value("materials") is QbStructBuffer.Array materials)
        {
            foreach (var entry in materials.Elements.OfType<List<QbStructBuffer.Component>>())
            {
                // Each entry holds a name and a number, both without a field name.
                if (entry.Find(field => field.Value is uint)?.Value is uint name)
                {
                    yield return (name, entry.Find(field => field.Value is int)?.Value as int? ?? 0);
                }
            }
        }
        else if (slot.Value("material") is uint material)
        {
            foreach (var pass in slot.Value("pass") is QbStructBuffer.Array passes
                         ? passes.Elements.OfType<int>()
                         : [slot.Value("pass") as int? ?? 0])
            {
                yield return (material, pass);
            }
        }
    }

    private static float Factor(float channel) => (byte)(channel * 255 + 0.5f) / 128f;

    private static Matrix3x2 Placement(QbScriptParameters choice)
    {
        var half = new Vector2(0.5f);
        return Matrix3x2.CreateTranslation(new Vector2(Number(choice, "uv_u"), Number(choice, "uv_v")) / 100)
               * Matrix3x2.CreateTranslation(-half)
               * Matrix3x2.CreateScale(Number(choice, "uv_scale") / 100)
               * Matrix3x2.CreateRotation(float.DegreesToRadians(Number(choice, "uv_rot")))
               * Matrix3x2.CreateTranslation(half);
    }

    private static float Number(QbScriptParameters choice, string name) => choice.Value(name) switch
    {
        float number => number,
        int number => number,
        _ => throw new InvalidDataException($"A moved picture has no '{name}'.")
    };

    private static string Suffix(int index) => index == 0 ? "" : index.ToString(CultureInfo.InvariantCulture);
}
