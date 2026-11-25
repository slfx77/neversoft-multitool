// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Portable source names and the shop idle selected by the Windows skater profile.</summary>
public sealed record Thps4PcSkaterMetadata(
    string Id, string BodyName, string BoardName, string SkeletonName, string DefaultPoseName,
    string IdleName, string IdleSourceName, float IdleDurationSeconds, string? DeckImageName,
    uint? DeckTextureChecksum, string? GriptapeImageName = null, uint? GriptapeTextureChecksum = null,
    IReadOnlyDictionary<string, string>? Clothing = null, IReadOnlyList<Thps4PcSkaterTextureMetadata>? Artwork = null,
    bool Flipped = false)
    : NativeRenderMetadata("thps4_pc_skater");

public sealed record Thps4PcSkaterTextureMetadata(string Slot, string ReplaceTexture, string Image, uint TextureChecksum);
