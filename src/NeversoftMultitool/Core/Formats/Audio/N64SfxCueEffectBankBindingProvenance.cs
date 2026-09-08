using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record N64SfxCueEffectBankBindingProvenance(
    string BindingBasis,
    string BfxSource,
    int BfxSerializedSize,
    string BfxSha256,
    string PointerSource,
    int PointerSerializedSize,
    string PointerSha256)
{
    internal static N64SfxCueEffectBankBindingProvenance Create(
        string bindingBasis,
        string bfxSource,
        ReadOnlySpan<byte> bfxData,
        string pointerSource,
        ReadOnlySpan<byte> pointerData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingBasis);
        ArgumentException.ThrowIfNullOrWhiteSpace(bfxSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(pointerSource);
        if (bfxData.IsEmpty)
        {
            throw new ArgumentException("N64 cue BFX provenance data is empty", nameof(bfxData));
        }

        if (pointerData.IsEmpty)
        {
            throw new ArgumentException("N64 cue PTR provenance data is empty", nameof(pointerData));
        }

        return new N64SfxCueEffectBankBindingProvenance(
            bindingBasis,
            bfxSource,
            bfxData.Length,
            Convert.ToHexString(SHA256.HashData(bfxData)),
            pointerSource,
            pointerData.Length,
            Convert.ToHexString(SHA256.HashData(pointerData)));
    }
}
