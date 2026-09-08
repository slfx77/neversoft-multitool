namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

internal readonly record struct Ps3ImgPayloadResolution(
    Ps3ImgPayloadStatus Status,
    byte[]? Bytes,
    string? Location,
    Ps3ImgPayloadSource Source,
    string Message)
{
    public bool Found => Status == Ps3ImgPayloadStatus.Found && Bytes != null;

    public static Ps3ImgPayloadResolution Success(
        byte[] bytes,
        string location,
        Ps3ImgPayloadSource source)
    {
        return new Ps3ImgPayloadResolution(
            Ps3ImgPayloadStatus.Found, bytes, location, source, "");
    }

    public static Ps3ImgPayloadResolution Missing(string message)
    {
        return new Ps3ImgPayloadResolution(
            Ps3ImgPayloadStatus.Missing, null, null, Ps3ImgPayloadSource.None, message);
    }

    public static Ps3ImgPayloadResolution Error(string message)
    {
        return new Ps3ImgPayloadResolution(
            Ps3ImgPayloadStatus.Error, null, null, Ps3ImgPayloadSource.None, message);
    }
}
