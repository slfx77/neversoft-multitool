// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using QbKey = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The default Warehouse restore list, with each source selector and transform retained in order.</summary>
internal sealed record ProvingGroundWarehousePlacements(IReadOnlyList<ProvingGroundWarehousePlacements.Placement> Items)
    : NativeRenderMetadata("ProvingGroundWarehousePlacements")
{
    private const string RampCatalog = "CAP_Ramp_Objects";
    private const string BlingCatalog = "CAP_Bling_Objects";
    private const uint BlingPieceType = 0x3BE72645;
    private const uint RampPieceType = 0x9F692A28;
    private const uint SpecialPieceType = 0xB394C01C;

    // The three-component quat field is stored unmodified until the retail transform convention is verified.
    internal sealed record Placement(ProvingGroundWarehouseProp Prop, uint PieceType, int PieceIndex,
        string ModelPath, Vector3 Position, Vector3 OrientationVector);

    internal static ProvingGroundWarehousePlacements? TryRead(AssetSource lounge, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = lounge switch
        {
            ArchiveAssetSource archive => archive.Backend.ArchivePath,
            { FileSystemPath: { } file } => ProvingGroundPs3ParkSource.FindPackages(file).SingleOrDefault(),
            _ => null
        };
        if (path is null || CatalogPath(path) is not { } package)
        {
            return null;
        }
        try
        {
            using var scripts = ArchiveFileSystem.TryOpen(package);
            if (scripts is null)
            {
                return null;
            }
            var xbox = package.EndsWith(".xen", StringComparison.OrdinalIgnoreCase);
            return Read(
                ReadScript(0x67A113DD, 0xFD136F85),
                ReadScript(0xEDF534BF, 0xF2D23F38),
                ReadScript(0xD75DBED6, 0x29D881EE),
                ReadScript(0x8C45B2F7, 0xAF8E7A38),
                token);

            Thps3ProQb ReadScript(uint name, uint fullName) =>
                P8SkaterSources.Script(scripts, name, fullName, token, sectionedWideStrings: xbox)
                ?? throw new InvalidDataException($"Missing original Warehouse catalog script {name:X8}.");
        }
        catch (Exception error) when (error is (InvalidDataException or IOException or UnauthorizedAccessException) &&
                                      ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            // Missing optional Warehouse scripts must not prevent opening the uncomposed Lounge.
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string? CatalogPath(string zonePackage)
    {
        var file = new FileInfo(zonePackage);
        var zones = file.Directory;
        if (zones?.Name.Equals("ZONES", StringComparison.OrdinalIgnoreCase) != true || zones.Parent is not { } root)
        {
            return null;
        }
        if (file.Name.Equals("z_crib.pak.xen", StringComparison.OrdinalIgnoreCase) &&
            root.Name.Equals("COMPRESSED", StringComparison.OrdinalIgnoreCase) &&
            root.Parent?.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase) == true)
        {
            return FileSystemAssetSource.FindRelativeFile(root.FullName, "PAK/qb.pak.xen");
        }
        return file.Name.Equals("z_crib.pak.ps3", StringComparison.OrdinalIgnoreCase) &&
            root.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase)
            ? FileSystemAssetSource.FindRelativeFile(root.FullName, "PAK/qb.pak.ps3") : null;
    }

    private static ProvingGroundWarehousePlacements Read(Thps3ProQb placementScript, Thps3ProQb constructionScript,
        Thps3ProQb rampScript, Thps3ProQb blingScript, CancellationToken token)
    {
        var construction = constructionScript.RequireGlobal("ConstructionTypes");
        if (!HasReference(construction, RampCatalog) || !HasReference(construction, BlingCatalog))
        {
            throw constructionScript.Bad("The Warehouse ramp or bling catalog reference is missing.");
        }
        var ramps = rampScript.RequireGlobal(RampCatalog).Require("ramps").Elements().ToArray();
        var special = construction.Require("special").Elements().ToArray();
        var bling = blingScript.RequireGlobal("CAP_Bling_Object_Raw_List").Elements()
            .Where(row => row.Require("type").Key == BlingPieceType).ToArray();

        var placements = new List<Placement>();
        foreach (var value in placementScript.RequireGlobal("crib_default_pieces").Elements())
        {
            token.ThrowIfCancellationRequested();
            var type = value.Require("piece_type").Key;
            var index = value.Require("piece_index").Integer;
            var catalog = type switch
            {
                RampPieceType => ramps,
                SpecialPieceType => special,
                BlingPieceType => bling,
                _ => null
            };
            if (catalog is null || (uint)index >= (uint)catalog.Length)
            {
                throw placementScript.Bad($"Warehouse piece {type:X8} at index {index} has no catalog entry.");
            }
            var model = catalog[index].Require("model").Text;
            var stem = model[(Math.Max(model.LastIndexOf('\\'), model.LastIndexOf('/')) + 1)..];
            var name = QbKey.HashLower(stem);
            var prop = ProvingGroundWarehouseProp.All.SingleOrDefault(item => item.NameKey == name)
                ?? throw placementScript.Bad($"Unsupported Warehouse model {model}.");
            var position = value.Require("pos").Vector;
            var orientation = value.Require("quat").Vector;
            if (!Finite(position) || !Finite(orientation))
            {
                throw placementScript.Bad("A Warehouse piece has a nonfinite transform.");
            }
            placements.Add(new Placement(prop, type, index, model, position, orientation));
        }
        if (placements.Count == 0)
        {
            throw placementScript.Bad("The Warehouse restore list is empty.");
        }
        return new ProvingGroundWarehousePlacements(placements.AsReadOnly());
    }

    private static bool HasReference(Thps3ProQb.Value construction, string name)
    {
        var key = QbKey.HashLower(name);
        return construction.Fields().Count(field => field.Data is null && field.Key.Key == key) == 1;
    }

    private static bool Finite(Vector3 vector) =>
        float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z);
}
