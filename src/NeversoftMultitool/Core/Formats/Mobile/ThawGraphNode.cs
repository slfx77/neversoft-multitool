using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed class ThawGraphNode(int index, short type, int offset)
{
    public int Index { get; } = index;
    public short Type { get; } = type;
    public int Offset { get; } = offset;
    public int? EndOffset { get; internal set; }
    public bool Parsed { get; internal set; }
    public int? ScalarValue { get; internal set; }
    public int[]? IntegerValues { get; internal set; }
    public string? PayloadKind { get; internal set; }
    public string? PayloadSha256 { get; internal set; }
    public int PayloadLength => Bytes?.Length ?? 0;
    public int? PaletteNode { get; internal set; }
    public int? TemplateNode { get; internal set; }
    public int? PaletteMemberIndex { get; internal set; }
    public int? TemplateMemberIndex { get; internal set; }
    internal byte[]? RetainedTemplate { get; set; }
    public byte? RawRetainTemplate { get; internal set; }
    public int Width { get; internal set; }
    public int Height { get; internal set; }
    public string? PngSha256 { get; internal set; }
    public string? RgbaSha256 { get; internal set; }
    public IReadOnlyList<ThawGraphNativeField> NativeFields { get; internal set; } = [];
    [JsonIgnore] public byte[]? Bytes { get; internal set; }
    [JsonIgnore] public byte[]? Png { get; internal set; }
    [JsonIgnore] public byte[]? Pixels { get; internal set; }
}
