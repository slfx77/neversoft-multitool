namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

internal readonly record struct NextGenVramPayloadResolution(
    byte[]? Bytes,
    string? Location,
    string? FileSystemPath,
    NextGenVramPayloadSource Source)
{
    public static NextGenVramPayloadResolution Missing { get; } = new(
        null, null, null, NextGenVramPayloadSource.None);

    public static NextGenVramPayloadResolution Success(
        byte[] bytes,
        string location,
        string? fileSystemPath,
        NextGenVramPayloadSource source)
    {
        return new NextGenVramPayloadResolution(bytes, location, fileSystemPath, source);
    }
}
