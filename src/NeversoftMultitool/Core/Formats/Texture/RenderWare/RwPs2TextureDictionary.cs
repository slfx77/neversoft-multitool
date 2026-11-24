namespace NeversoftMultitool.Core.Formats.Texture.RenderWare;

/// <summary>Owns the selected dictionary bytes so a later GS raster request needs no open file or archive.</summary>
internal sealed class RwPs2TextureDictionary(byte[] encoded, bool allowWorldMipmaps = false, bool allowOutfitExtensions = false)
{
    private readonly Lock _gate = new();
    private IReadOnlyList<RwPs2NativeTexture>? _textures;
    private string? _reason;

    /// <summary>The original TEX/TXD, including declarations outside the current native decoder.</summary>
    internal ReadOnlyMemory<byte> Encoded => encoded;

    internal (IReadOnlyList<RwPs2NativeTexture> Textures, string? Reason) Decode(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_textures is null)
            {
                try
                {
                    _textures = RwTxdNativeReader.Read(encoded, token, allowWorldMipmaps, allowOutfitExtensions);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    _reason = error.Message;
                    _textures = [];
                }
            }
            return (_textures, _reason);
        }
    }
}
