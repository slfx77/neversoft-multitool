namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Ordered serialized field; names use the audited 1.2.67 loader's symbols.</summary>
public sealed record ThawGraphNativeField(
    string Name,
    int Offset,
    string Storage,
    int? Value,
    int? NodeIndex,
    int? MemberIndex = null);
