using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Invoke the compiled Windows scanner, row binding and PNG export without a visible window.
// Expected pixels must come from the independent ROM census, never from this assembly.
if (args.Length != 5)
    throw new ArgumentException("application.dll game.gbc output-directory independent-levels.json fixture.jar");
var application = Path.GetFullPath(args[0]);
var input = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
var fixture = Path.GetFullPath(args[4]);
using var golden = JsonDocument.Parse(File.ReadAllBytes(args[3]));
var expected = golden.RootElement.GetProperty("levels");
var resolver = new AssemblyDependencyResolver(application);
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = resolver.ResolveAssemblyToPath(name);
    return path == null ? null : AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
};
AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
{
    var path = resolver.ResolveUnmanagedDllToPath(name);
    return path == null ? IntPtr.Zero : NativeLibrary.Load(path);
};
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(application);
var scanner = assembly.GetType("NeversoftMultitool.MeshConverterTabFileScanner", true)!;
var operations = assembly.GetType("NeversoftMultitool.GbcLevelTabOperations", true)!;
const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
object? Get(object instance, string property) => instance.GetType().GetProperty(property, InstanceFlags)!.GetValue(instance);
object? Invoke(Type type, string method, params object?[] values) => type.GetMethod(method, StaticFlags)!.Invoke(null, values);
void Require(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
var inputHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input)));
var fixtureHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fixture)));
var directOwnership = await OpenArchiveSourceAsync(input);
await using var directSession = directOwnership.Session;
await using var directOwner = directOwnership.Owner;
var direct = (IList)Invoke(scanner, "ScanOwnedArchive", input, directOwner, null, CancellationToken.None)!;
directOwner.GetType().GetMethod("CompleteScan", InstanceFlags)!.Invoke(directOwner, null);
var folder = (IList)Invoke(scanner, "ScanDirectory", Path.GetDirectoryName(input)!, null, CancellationToken.None)!;
var archiveOwnership = await OpenArchiveSourceAsync(fixture);
await using var archiveSession = archiveOwnership.Session;
await using var archiveOwner = archiveOwnership.Owner;
var archive = (IList)Invoke(scanner, "ScanOwnedArchive", fixture, archiveOwner, null, CancellationToken.None)!;
archiveOwner.GetType().GetMethod("CompleteScan", InstanceFlags)!.Invoke(archiveOwner, null);
Require(direct.Count == expected.GetArrayLength(), "Direct picker level count differs");
Require(folder.Count == direct.Count, "Folder level count differs");
Require(archive.Count == direct.Count, "Archive should include only the verified cartridge's levels");
Directory.CreateDirectory(output);
var rendered = new List<object>();
long pixels = 0;
foreach (var (route, rows) in new[] { ("direct", direct), ("folder", folder), ("archive", archive) })
{
    foreach (var row in rows)
    {
        Require((bool)Get(row!, "IsGbcLevel")!, "Scanner did not bind a GBC level");
        Require((bool)Get(row!, "IsLevelContent")!, "Row did not route to Levels");
        Require((int)Get(row!, "MeshCount")! == 0, "Image row fabricated a mesh count");
        var source = Get(row!, "GbcLevelSource")!;
        var index = (int)Get(source, "LevelIndex")!;
        var reference = expected[index];
        Require(Get(source, "DisplayName")!.Equals(reference.GetProperty("name").GetString()), "Source name differs");
        foreach (var layer in (IEnumerable)Get(source, "Layers")!)
        {
            var name = layer!.ToString()!;
            var picture = source.GetType().GetMethod("Render")!.Invoke(source, [layer])!;
            var rgba = (byte[])Get(picture, "Rgba")!;
            var hash = Convert.ToHexStringLower(SHA256.HashData(rgba));
            var width = (int)Get(picture, "Width")!;
            var height = (int)Get(picture, "Height")!;
            Require(width == reference.GetProperty("pixelWidth").GetInt32() &&
                height == reference.GetProperty("pixelHeight").GetInt32(), "Preview dimensions differ");
            Require(hash == reference.GetProperty(name == "Art" ? "backgroundRgbaSha256" : "diagnosticRgbaSha256").GetString(),
                "Preview pixels differ from independent ROM reference");
            pixels += (long)width * height;
            var path = Path.Combine(output, route, $"level_{index:D2}_{name}.png");
            Invoke(operations, "ExportPng", row, layer, path, CancellationToken.None);
            rendered.Add(new { route, index, layer = name, width, height, rgbaSha256 = hash,
                path = Path.GetRelativePath(output, path), pngSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) });
        }
    }
}
Require(inputHash == Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))), "Original cartridge changed");
Require(fixtureHash == Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fixture))), "Archive fixture changed");
var report = new { passed = true, application, input, inputHash, fixture, fixtureHash,
    directLevels = direct.Count, folderLevels = folder.Count, archiveLevels = archive.Count,
    previewPixels = pixels, exportedPngs = rendered.Count, rendered };
File.WriteAllText(Path.Combine(output, "ui-level-route-verification.json"),
    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
Console.WriteLine($"Windows Levels operations: {direct.Count} levels, three routes, {pixels} preview pixels, {rendered.Count} PNGs verified.");

/// <summary>Uses the application's real source lifetime while retaining archives through every pixel and export check.</summary>
/// <param name="path">The raw cartridge or archive tested through the single-file route.</param>
/// <returns>The session and source owner; callers dispose the owner before the session after all row reads finish.</returns>
async Task<(IAsyncDisposable Session, IAsyncDisposable Owner)> OpenArchiveSourceAsync(string path)
{
    var sessionType = Assembly.Load("Slfx77.Multitool.Core")
        .GetType("Slfx77.Multitool.Core.Browsing.BrowserSession", throwOnError: true)!;
    var sourceType = assembly.GetType("NeversoftMultitool.Core.Formats.ExploreArchiveSource", throwOnError: true)!;
    var ownerType = assembly.GetType("NeversoftMultitool.Core.Formats.Archives.ExploreSourceLifetime", throwOnError: true)!;
    var session = (IAsyncDisposable)Activator.CreateInstance(sessionType)!;
    IAsyncDisposable? source = null;
    try
    {
        source = (IAsyncDisposable)Activator.CreateInstance(sourceType, [path])!;
        await (ValueTask)sessionType.GetMethod("ReplaceAsync")!
            .Invoke(session, [source, CancellationToken.None])!;
        var snapshot = Get(session, "Current")!;
        var owner = (IAsyncDisposable)Activator.CreateInstance(ownerType, InstanceFlags,
            binder: null, args: [snapshot], culture: null)!;
        return (session, owner);
    }
    catch
    {
        try
        {
            var snapshot = Get(session, "Current");
            if (source != null && (snapshot == null || !ReferenceEquals(Get(snapshot, "Source"), source)))
            {
                await source.DisposeAsync();
            }
        }
        finally
        {
            await session.DisposeAsync();
        }
        throw;
    }
}
