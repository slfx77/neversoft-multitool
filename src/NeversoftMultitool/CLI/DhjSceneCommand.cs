using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using SharpGLTF.Schema2;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class DhjSceneCommand
{
    private static readonly IReadOnlyDictionary<string, string> SourceProfile = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["bi.class"] = "0f37158b605c700276b24fc14acc64ef958b853d74a4f49887770f0e2b059d03",
        ["bu.class"] = "122cb4071cf21b5953c3ce155b559f89f0566cff4e40102e2348f14748583420",
        ["ct.class"] = "bdd966fcfeefe6e8ec754b87d89343c66d25d17146dfd1d0eef4a532b68a4074",
        ["am.class"] = "31ebbe5ab9c070ea3d106c4ebb76439a474b5994b66908590a5e248c708af628",
        ["f.class"] = "dd32b22713cc1fd593e873f9e78411fa9c754ae956926e01d947cf9b8e42fadf",
        ["bk.class"] = "f719d3ddf02f148c7e7272e94e508763aadb1bb9599eeae4c03c710a00c615cd",
        ["af.class"] = "6802336e6c22da8c2c03ae4bda54add8a4377838d07e63f0a2639d5cc0aaa8b5",
        ["da.class"] = "d72f985a07147f879fbc0366c3ae5241055942fbfcd14ee537e14f41061ad628"
    };

    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Extracted Downhill Jam J2ME Contents directory" };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/dhj-scenes", Description = "Scene GLB, separate sky GLB and full source manifest directory" };
        var track = new Option<string?>("-t", "--track") { Description = "One input-relative .track member, such as data/3d/cn_01.track; default all tracks" };
        var command = new Command("dhj-scene", "Export all authored Downhill Jam track placements at source frame zero");
        command.Arguments.Add(input); command.Options.Add(output); command.Options.Add(track);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, result.GetValue(track), token)));
        return command;
    }

    internal static int Execute(string input, string output, string? selectedTrack = null, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            input = Path.GetFullPath(input); output = Path.GetFullPath(output);
            if (!Directory.Exists(input)) throw new DirectoryNotFoundException("Expected an extracted DHJ Contents directory");
            var inventory = Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Take(16_385).ToArray();
            if (inventory.Length > 16_384 || inventory.Sum(path => new FileInfo(path).Length) > 256L * 1024 * 1024)
                throw new InvalidDataException("DHJ source inventory exceeds 16,384 files or 256 MiB");
            var sourceClasses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var profile in SourceProfile)
            {
                var bytes = Read(profile.Key) ?? throw new FileNotFoundException("Missing source-profile class", profile.Key);
                var hash = Hash(bytes);
                if (hash != profile.Value) throw new InvalidDataException($"Unsupported DHJ source revision: {profile.Key}");
                sourceClasses.Add(profile.Key, hash);
            }
            var tracks = selectedTrack == null
                ? inventory.Where(path => Path.GetExtension(path).Equals(".track", StringComparison.OrdinalIgnoreCase))
                    .Select(path => Path.GetRelativePath(input, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
                : [selectedTrack.Replace('\\', '/')];
            if (tracks.Length is 0 or > 64) throw new InvalidDataException("Expected 1–64 bounded DHJ track members");
            var protectedSources = SourceSafeOutputFile.PrepareSources(inventory, token);
            var outputs = new List<(string Path, byte[] Data)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalBytes = 0;
            var placements = 0; var triangles = 0;
            foreach (var member in tracks)
            {
                token.ThrowIfCancellationRequested();
                var source = Read(member) ?? throw new FileNotFoundException("Missing selected track", member);
                var track = DhjTrackFile.Parse(source, token);
                var name = Path.GetFileNameWithoutExtension(member);
                var scene = DhjSceneGeometryWriter.Build(track, name, Read, token);
                var body = Glb(scene.Scene, "scene.glb", scene.Instances.Sum(instance => instance.OmittedCoincidentTriangles.Length));
                var sky = Glb(scene.Sky, "sky.glb", scene.SkyOmittedCoincidentTriangles.Length);
                var manifest = new DhjSceneManifest(1, "Downhill Jam J2ME authored track", member, Hash(source), source.Length,
                    sourceClasses, "Original source axes/units; origin is header StartCell, with fixed 4096-unit X/Z cell spacing. Native fixed-point placement bases are baked into positions and normals.",
                    "All authored model placements, including flagged/cullable entries; same-stem MTRA action 0 at source frame 0 when present. No gameplay culling, camera, playback rate or simulation is inferred.",
                    "Sky is a separate static Figure binding. f.class suppresses affine translation for camera-centered drawing; sky.glb carries the common camera-centered sky tag.",
                    "Original texture bindings, palette-index-zero key, nearest/clamp UV sampling and double-sided flags preserved. Native lighting/specular and add/subtract blend equations remain portable previews. Authored normals are never averaged across coincident positions.",
                    track, scene.Models, scene.Textures, scene.Instances,
                    new DhjSceneSkyManifest(track.Sky, scene.SkyOmittedCoincidentTriangles), body.Info, sky.Info);
                Add(name + "/scene.glb", body.Bytes); Add(name + "/sky.glb", sky.Bytes);
                Add(name + "/scene.json", JsonSerializer.SerializeToUtf8Bytes(manifest, DhjSceneJsonContext.Default.DhjSceneManifest));
                placements += scene.Instances.Length; triangles += body.Info.ExportTriangles;
            }
            foreach (var item in outputs) { token.ThrowIfCancellationRequested(); protectedSources.RejectAliases(item.Path); }
            foreach (var item in outputs)
                SourceSafeOutputFile.WriteTransactionally(item.Path, protectedSources,
                    temporary => File.WriteAllBytes(temporary, item.Data), token);
            AnsiConsole.MarkupLine($"Exported [green]{tracks.Length}[/] DHJ tracks: {placements:N0} authored placements, {triangles:N0} saved world triangles, and separate skies.");
            AnsiConsole.MarkupLine("[grey]Source-frame-zero poses, start-cell-relative world coordinates; native material effects remain portable previews. Full source bindings and omitted triangles are retained in scene.json.[/]");
            return 0;

            byte[]? Read(string member)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(input, member, "DHJ scene source");
                if (!File.Exists(path)) return null;
                if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("DHJ scene member exceeds four MiB");
                return File.ReadAllBytes(path);
            }
            void Add(string relative, byte[] bytes)
            {
                var path = ArchiveExtractionPath.GetContainedPath(output, relative, "DHJ scene output");
                if (!names.Add(path)) throw new InvalidDataException("DHJ scene outputs collide");
                totalBytes += bytes.Length;
                if (totalBytes > 512L * 1024 * 1024) throw new InvalidDataException("DHJ output plan exceeds 512 MiB");
                outputs.Add((path, bytes));
            }
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                  or ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]DHJ scene export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static (byte[] Bytes, DhjSceneOutputManifest Info) Glb(ModelDocument document, string name, int omitted)
    {
        var (bytes, submitted) = ModelExportService.BuildGlbBytes(document);
        if (bytes == null) throw new InvalidDataException("DHJ source binding has no exportable scene document");
        using var stream = new MemoryStream(bytes);
        var saved = ModelRoot.ReadGLB(stream).LogicalMeshes.SelectMany(mesh => mesh.Primitives)
            .Sum(primitive => primitive.GetTriangleIndices().Count());
        if (saved + omitted != submitted) throw new InvalidDataException("Unexplained DHJ GLB triangle loss");
        return (bytes, new(name, Hash(bytes), bytes.Length, submitted, saved));
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

internal sealed record DhjSceneOutputManifest(string File, string Sha256, int Bytes, int SubmittedTriangles, int ExportTriangles);
internal sealed record DhjSceneSkyManifest(DhjTrackFile.Binding Binding, DhjSceneGeometryWriter.OmittedTriangle[] OmittedCoincidentTriangles);
internal sealed record DhjSceneManifest(int SchemaVersion, string Format, string Source, string SourceSha256, int SourceBytes,
    IReadOnlyDictionary<string, string> SourceClassSha256, string Coordinates, string PosePolicy, string SkyPolicy, string MaterialPolicy,
    DhjTrackFile Track, DhjSceneGeometryWriter.ModelSource[] Models, DhjSceneGeometryWriter.TextureSource[] Textures,
    DhjSceneGeometryWriter.Instance[] Placements, DhjSceneSkyManifest Sky,
    DhjSceneOutputManifest SceneOutput, DhjSceneOutputManifest SkyOutput);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DhjSceneManifest))]
[JsonSerializable(typeof(MascotCapsuleModel.Bone), TypeInfoPropertyName = "ModelBone")]
[JsonSerializable(typeof(MascotCapsuleModel.Bone[]), TypeInfoPropertyName = "ModelBones")]
[JsonSerializable(typeof(MascotCapsuleActionTable.Bone), TypeInfoPropertyName = "ActionBone")]
[JsonSerializable(typeof(MascotCapsuleActionTable.Bone[]), TypeInfoPropertyName = "ActionBones")]
internal sealed partial class DhjSceneJsonContext : JsonSerializerContext
{
}
