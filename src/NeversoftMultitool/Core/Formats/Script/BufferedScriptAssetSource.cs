namespace NeversoftMultitool.Core.Formats.Script;

internal sealed class BufferedScriptAssetSource(
    string displayName,
    string entryName,
    byte[] bytes) : AssetSource
{
    public override string DisplayName => displayName;
    public override string EntryName => entryName;

    public override byte[] ReadBytes()
    {
        return bytes;
    }

    public override bool CompanionExists(string nameWithExtension)
    {
        return false;
    }

    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        return null;
    }

    public override byte[]? TryReadCompanion(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        return null;
    }
}
