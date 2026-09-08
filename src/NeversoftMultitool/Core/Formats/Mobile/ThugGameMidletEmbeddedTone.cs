using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletEmbeddedTone(
    string Field,
    int BytecodeOffset,
    int BytecodeEndExclusive,
    int ClassFileOffset,
    int FieldReference,
    IReadOnlyList<int> CueIds,
    string Sha256,
    [property: JsonIgnore] byte[] Bytes)
{
    public string FileName => $"embedded_{Field}.ott";
    public int Length => Bytes.Length;
    public string Method => "<clinit>()V";
    public int MethodCodeFileOffset => ThugGameMidletEmbeddedAudio.MethodCodeFileOffset;
}
