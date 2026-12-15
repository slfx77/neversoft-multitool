// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>One layer of a created graphic: a picture piece, or a line of text.</summary>
/// <param name="Order">The place in the stack. Zero is at the back.</param>
/// <param name="Picture">The picture piece's name as a checksum, or zero for a layer of text.</param>
/// <param name="Text">The text, empty for a picture.</param>
/// <param name="Font">The index of the text's font in the game's list.</param>
/// <param name="Centre">The centre on the 64 by 64 canvas, with Y down.</param>
/// <param name="Rotation">The clockwise turn in degrees.</param>
/// <param name="Scale">The size. One draws a 64 by 64 piece over the whole canvas.</param>
/// <param name="FlipX">Whether left and right are swapped.</param>
/// <param name="FlipY">Whether top and bottom are swapped.</param>
/// <param name="Hue">The colour's hue in degrees.</param>
/// <param name="Saturation">The colour's saturation in percent.</param>
/// <param name="Value">The colour's value in percent.</param>
/// <param name="Alpha">The opacity. 128 is opaque.</param>
internal sealed record CreatedGraphicLayer(int Order, uint Picture, string Text, int Font, Vector2 Centre, float Rotation,
    float Scale, bool FlipX, bool FlipY, float Hue, float Saturation, float Value, float Alpha);

/// <summary>A graphic made in Underground 2's editor, for a shirt, a board or a spray tag.</summary>
/// <param name="Layers">The layers in use, from the back to the front. The editor has ten.</param>
internal sealed record CreatedGraphic(IReadOnlyList<CreatedGraphicLayer> Layers)
{
    /// <summary>The canvas is this many pixels wide and high.</summary>
    internal const int Canvas = 64;

    /// <summary>The field a save keeps the layers in.</summary>
    internal const string LayersField = "layer_infos";

    /// <summary>The field the game's ready-made graphics keep the layers in.</summary>
    internal const string ReadyMadeLayersField = "premade_layer_infos";

    /// <summary>Reads the graphic a save or a ready-made entry holds.</summary>
    /// <param name="fields">The save's data, or the entry's fields.</param>
    /// <param name="layersField">The field with the layers.</param>
    /// <returns>The graphic, or null when there is none.</returns>
    /// <exception cref="InvalidDataException">A layer lacks a field.</exception>
    internal static CreatedGraphic? TryRead(IReadOnlyList<QbStructBuffer.Component> fields, string layersField = LayersField)
    {
        var layers = fields.Structs(layersField);
        return layers.Count == 0
            ? null
            : new CreatedGraphic([.. layers.Select(ReadLayer).OfType<CreatedGraphicLayer>().OrderBy(layer => layer.Order)]);
    }

    private static CreatedGraphicLayer? ReadLayer(IReadOnlyList<QbStructBuffer.Component> layer)
    {
        var none = QbChecksum.HashLower("none");
        var picture = layer.Key("texture_id") ?? none;
        var text = picture == none ? layer.Value<string>("string") ?? "" : "";
        if (picture == none && text.Length == 0)
        {
            return null;
        }

        if (layer.Value<QbStructBuffer.Array>("hsva")?.Elements is not { Count: 4 } colour)
        {
            throw new InvalidDataException("A graphic's layer has no colour.");
        }

        return new CreatedGraphicLayer(layer.Integer("layer_id") ?? 0, picture == none ? 0 : picture, text,
            layer.Integer("font_id") ?? 0, new Vector2(Required("pos_x"), Required("pos_y")), Required("rot"), Required("scale"),
            layer.Integer("flip_h") == 1, layer.Integer("flip_v") == 1, Part(0), Part(1), Part(2), Part(3));

        float Required(string name) => layer.Number(name)
            ?? throw new InvalidDataException($"A graphic's layer has no '{name}'.");

        float Part(int index) => colour[index] switch
        {
            int whole => whole,
            float number => number,
            _ => throw new InvalidDataException("A graphic's colour is not a list of numbers.")
        };
    }
}
