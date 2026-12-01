// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original packaged models available in the Proving Ground construction catalogs.</summary>
internal static class ProvingGroundPropCatalog
{
    internal const uint ModelType = 0x9BCC234D;
    internal const uint TextureType = 0x8BFA5E8E;

    internal sealed record Entry(string Name, string PackageStem, uint ModelKey, uint NameKey,
        uint TextureKey, uint TextureParentKey, Ps3Vram Vram);

    internal sealed record Ps3Vram(uint GeometryKey, uint TextureKey, bool EmptyLocalTextures = false);

    internal static IReadOnlyList<Entry> WarehouseDefaults { get; } = Array.AsReadOnly<Entry>(
    [
        new("Small Kicker", "rigger_pieces", 0xE4F0D254, 0x485761B1, 0xF4C6AF97, 0xE01D52F1,
            new(0x19922B2E, 0x9529EE05)),
        new("Bridge Barrier", "crib_objects", 0x4F126612, 0x67D31144, 0x5F241BD1, 0,
            new(0xB2709F68, 0x3ECB5A43)),
        new("Water Wood", "crib_objects", 0xEB363566, 0x62D14043, 0xFB0048A5, 0,
            new(0x1654CC1C, 0x9AEF0937)),
        new("Girder", "crib_objects", 0xF98D6482, 0xB1DB4C2F, 0xE9BB1941, 0,
            new(0x04EF9DF8, 0x885458D3)),
        new("QP Barrier", "crib_objects", 0xA79FC35F, 0xDA6EE3A9, 0xB7A9BE9C, 0,
            new(0x5AFD3A25, 0xD646FF0E)),
        new("PB Natas", "crib_objects", 0xF30E2F0F, 0x5EDE99A7, 0xE33852CC, 0,
            new(0x0E6CD675, 0x82D7135E)),
        new("Slums Dumpster", "crib_objects", 0x2B960695, 0x5C411F66, 0x3BA07B56, 0,
            new(0xD6F4FFEF, 0x5A4F3AC4)),
        new("Camera Stand", "rigger_pieces", 0xD5E27019, 0x0B65F9BB, 0xC5D40DDA, 0xE01D52F1,
            new(0x28808963, 0xA43B4C48, EmptyLocalTextures: true))
    ]);

    // CAP_Ramp_Objects includes Small Kicker in the default layout and these three additional selectable ramps.
    internal static IReadOnlyList<Entry> All { get; } = Array.AsReadOnly<Entry>(
    [
        .. WarehouseDefaults,
        new("Large Kicker", "rigger_pieces", 0x9080B154, 0x6D423EE6, 0x80B6CC97, 0xE01D52F1,
            new(0x6DE2482E, 0xE1598D05)),
        new("Boost Kicker", "rigger_pieces", 0xDA3BE755, 0x4568EE6E, 0xCA0D9A96, 0xE01D52F1,
            new(0x27591E2F, 0xABE2DB04)),
        new("Funbox", "rigger_pieces", 0x91559429, 0x77EB60C7, 0x8163E9EA, 0xE01D52F1,
            new(0x6C376D53, 0xE08CA878))
    ]);
}
