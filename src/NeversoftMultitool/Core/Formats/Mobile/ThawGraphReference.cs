namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawGraphReference(int Offset, short Tag, int? NodeIndex, string Scope, int? MemberIndex = null);
