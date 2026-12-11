using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length is < 4 or > 5)
    throw new ArgumentException("Expected Windows application DLL, cartridge, fresh output directory, independent GbcThpsNTextures.json, and optional synthetic JAR");
var application = Path.GetFullPath(args[0]);
var input = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
var reference = Path.GetFullPath(args[3]);
var archive = args.Length == 5 ? Path.GetFullPath(args[4]) : null;
string HashFile(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
Require(!File.Exists(output) && (!Directory.Exists(output) || !Directory.EnumerateFileSystemEntries(output).Any()), "Output directory must be fresh");
var sourceHash = HashFile(input);
var archiveHash = archive is null ? null : HashFile(archive);
var referenceHash = HashFile(reference);
using var golden = JsonDocument.Parse(File.ReadAllBytes(reference));
// Dedicated bitmap Core/CLI tests and archived route reports retain their old
// references. The broader Texture route must not silently truncate to those.
Require(golden.RootElement.TryGetProperty("entries", out var expected),
    "Texture routes require the combined entries reference from make_gbc_texture_reference.py; bitmap-only expectations remain separate.");
var count = expected.GetArrayLength();
var bitmapCount = golden.RootElement.GetProperty("bitmapCount").GetInt32();
var spriteCount = golden.RootElement.GetProperty("spriteFrameCount").GetInt32();
var spriteAnchors = expected.EnumerateArray().Count(entry => entry.GetProperty("kind").GetString() == "sprite"
    && entry.GetProperty("objectAnchorX").ValueKind != JsonValueKind.Null);
var emptySpritePreviews = expected.EnumerateArray().Count(entry => entry.GetProperty("sourceKind").GetString() == "source-bound-empty-generic-sprite");
var fontCount = golden.RootElement.GetProperty("fontAtlasCount").GetInt32();
var title = golden.RootElement.GetProperty("title").GetInt32();
var titleId = title == 1 ? "thps-gbc" : $"thps{title}-gbc";
Require(bitmapCount + spriteCount + fontCount == count, "Independent reference counts differ");
var appendedBitmaps = expected.EnumerateArray().Count(entry => entry.GetProperty("sourceKind").GetString() == "extra-scrolling");
var prefixBitmaps = bitmapCount - appendedBitmaps;
var appendedSprites = expected.EnumerateArray().Count(entry => entry.GetProperty("sourceKind").GetString() == "source-bound-group0-sprite");
var prefixSprites = spriteCount - appendedSprites;
var appendedBitmapStart = prefixBitmaps + prefixSprites + fontCount;
for (var index = 0; index < count; index++)
{
    Require(expected[index].GetProperty("index").GetInt32() == index, "Reference index differs");
    var kind = index < prefixBitmaps ? "bitmap" : index < prefixBitmaps + prefixSprites ? "sprite"
        : index < appendedBitmapStart ? "font" : index < appendedBitmapStart + appendedBitmaps ? "bitmap" : "sprite";
    Require(expected[index].GetProperty("kind").GetString() == kind, "Reference lost the existing bitmap/sprite indices");
    if (index >= appendedBitmapStart && index < appendedBitmapStart + appendedBitmaps)
        Require(expected[index].GetProperty("sourceKind").GetString() == "extra-scrolling", "Unexpected appended image family");
    if (index >= count - appendedSprites)
        Require(expected[index].GetProperty("sourceKind").GetString() == "source-bound-group0-sprite", "Unexpected appended sprite family");
}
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
var operations = assembly.GetType("NeversoftMultitool.TextureTabTextureOperations", true)!;
var scanner = assembly.GetType("NeversoftMultitool.TextureTabFileScanner", true)!;
var cache = assembly.GetType("NeversoftMultitool.Core.Formats.Gbc.GbcTextureSourceCache", true)!;
object? Invoke(Type owner, string method, params object?[] values) => owner
    .GetMethods(BindingFlags.Public | BindingFlags.Static)
    .Single(candidate => candidate.Name == method && candidate.GetParameters().Length == values.Length).Invoke(null, values);
object? Property(object value, string property) => value.GetType()
    .GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(value);
void Match(object actual, string property, JsonElement row, string key, string location)
{
    var wanted = row.GetProperty(key);
    object? value = wanted.ValueKind switch
    {
        JsonValueKind.Null => null, JsonValueKind.Number => wanted.GetInt32(),
        JsonValueKind.String => wanted.GetString(), _ => throw new InvalidDataException("Unexpected metadata type")
    };
    Require(Equals(value, Property(actual, property)), $"{location}: {property} differs from independent {key}");
}
var metadata = new (string Property, string Key)[]
{
    ("Index","index"),("Kind","kind"),("Name","name"),("Width","width"),("Height","height"),
    ("RelativePngPath","relativePngPath"),("BitmapIndex","bitmapIndex"),("SourceKind","sourceKind"),("SourceMapIndex","sourceMapIndex"),
    ("ContextIndex","contextIndex"),("FrameIndex","frameIndex"),("SourceFrameIndex","sourceFrameIndex"),("ClothingIndex","clothingIndex"),
    ("MinimumOamOffsetX","minimumOamOffsetX"),("MinimumOamOffsetY","minimumOamOffsetY"),
    ("PixelOriginOffsetX","pixelOriginOffsetX"),("PixelOriginOffsetY","pixelOriginOffsetY"),
    ("ObjectAnchorX","objectAnchorX"),("ObjectAnchorY","objectAnchorY"),("TilemapX","tilemapX"),("TilemapY","tilemapY"),
    ("FontSheetIndex","fontSheetIndex"),("PaletteStyleIndex","paletteStyleIndex")
};
var rowMetadata = new (string Property, string Key)[]
{
    ("Index","index"),("ImageKind","kind"),("ResolvedName","name"),("Width","width"),("Height","height"),
    ("SourceContextIndex","contextIndex"),("SourceFrameIndex","sourceFrameIndex"),("SourceClothingIndex","clothingIndex"),
    ("PixelOriginOffsetX","pixelOriginOffsetX"),("PixelOriginOffsetY","pixelOriginOffsetY"),
    ("ObjectAnchorX","objectAnchorX"),("ObjectAnchorY","objectAnchorY"),
    ("FontSheetIndex","fontSheetIndex"),("PaletteStyleIndex","paletteStyleIndex")
};
// Independently reproduce the public path policy, retaining the cartridge suffix.
string ImageDirectory(string routeRoot, string relative)
{
    var parts = relative.Replace('\\','/').Split("::", StringSplitOptions.None);
    if (parts.Length > 1) parts[0] = Path.GetFileName(parts[0]);
    return Path.GetFullPath(Path.Combine(routeRoot, string.Join('/', parts) + "-images", titleId));
}
object ScanOne(string method, string path, int rejected)
{
    var scan = Invoke(scanner, method, path, null, CancellationToken.None)!;
    var supported = (IList)Property(scan,"Supported")!;
    Require(supported.Count == 1, $"{method}: expected one supported cartridge");
    Require(((ICollection)Property(scan,"Unsupported")!).Count == rejected, $"{method}: rejected cartridge count differs");
    return supported[0]!;
}
var routes = new List<object>();long totalPreviewPixels = 0;int totalPngs = 0;
void VerifyRoute(string routeName, object parent, int rejected)
{
    var source = Property(parent,"Source")!;var format = Property(parent,"Format")!;
    Require(format.ToString() == "GbcImages", $"{routeName}: classification differs");
    var catalog = Invoke(cache,"Get",source,CancellationToken.None)!;
    Require((int)Property(catalog,"BitmapCount")! == bitmapCount && (int)Property(catalog,"SpriteFrameCount")! == spriteCount
        && (int)Property(catalog,"FontAtlasCount")! == fontCount,
        $"{routeName}: catalog owner counts differ");
    Require((string)Property(catalog,"FormatLabel")! == golden.RootElement.GetProperty("formatLabel").GetString(), $"{routeName}: format label differs");
    Require((string)Property(catalog,"RomSha256")! == sourceHash, $"{routeName}: source snapshot differs");
    var facadeEntries = ((IEnumerable)Property(catalog,"Entries")!).Cast<object>().ToArray();
    Require(facadeEntries.Length == count, $"{routeName}: facade entry count differs");
    Require((int)Invoke(operations,"CountTextures",source,format)! == count, $"{routeName}: texture count differs");
    var children = (IList)Invoke(operations,"EnumerateChildren",parent)!;
    Require(children.Count == count, $"{routeName}: child count differs");
    long pixels = 0;
    for (var index = 0; index < count; index++)
    {
        var row = expected[index];var location = $"{routeName} entry {index}";
        foreach (var pair in metadata) Match(facadeEntries[index],pair.Property,row,pair.Key,location);
        foreach (var pair in rowMetadata) Match(children[index]!,pair.Property,row,pair.Key,location);
        Require(ReferenceEquals(Property(children[index]!,"Parent"),parent), $"{location}: parent ownership differs");
        Require((string?)Property(children[index]!,"CoordinatePolicy") == (string?)Property(facadeEntries[index],"CoordinatePolicy"), $"{location}: coordinate policy differs");
        Require((Property(children[index]!,"AnchorDisplay") is not null) == (row.GetProperty("objectAnchorX").ValueKind != JsonValueKind.Null), $"{location}: displayed anchor differs");
        if (row.GetProperty("sourceKind").GetString() == "source-bound-empty-generic-sprite")
        {
            Require(row.GetProperty("width").GetInt32() == 1 && row.GetProperty("height").GetInt32() == 1,
                $"{location}: empty preview extent differs");
            Require(((string)Property(children[index]!,"CoordinatePolicy")!).Contains("Empty source geometry")
                && ((string)Property(children[index]!,"CoordinatePolicy")!).Contains("artificial transparent 1x1"),
                $"{location}: empty source geometry was presented as a placed sprite");
        }
        var preview = ((byte[],int,int))Invoke(operations,"GetPreviewRgba",source,index,format,CancellationToken.None)!;
        var width = row.GetProperty("width").GetInt32();var height = row.GetProperty("height").GetInt32();
        Require(preview.Item2 == width && preview.Item3 == height, $"{location}: preview dimensions differ");
        Require(Convert.ToHexStringLower(SHA256.HashData(preview.Item1)) == row.GetProperty("rgbaSha256").GetString(), $"{location}: preview pixels differ");
        pixels += (long)width * height;
    }
    Require(pixels == golden.RootElement.GetProperty("pixels").GetInt64(), $"{routeName}: pixel total differs");
    Require(Invoke(operations,"GetPreviewRgba",source,count,format) == null, $"{routeName}: invalid preview index admitted");
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();var rejectedCancellation = false;
        try { Invoke(operations,"GetPreviewRgba",source,0,format,cancelled.Token); }
        catch (TargetInvocationException failure) when (failure.InnerException is OperationCanceledException) { rejectedCancellation = true; }
        Require(rejectedCancellation, $"{routeName}: cancelled preview admitted");
    }
    Require(ReferenceEquals(catalog,Invoke(cache,"Get",source,CancellationToken.None)), $"{routeName}: parsed source cache was replaced");
    var routeRoot = Path.Combine(output,routeName);
    var directory = ImageDirectory(routeRoot,(string)Property(parent,"RelativePath")!);
    var extracted = ((int,int,bool,bool))Invoke(operations,"ExtractTextures",parent,routeRoot,true,false,false,CancellationToken.None)!;
    Require(extracted == (count,count,false,true), $"{routeName}: export result differs");
    Require(Directory.Exists(directory), $"{routeName}: export directory differs from independent naming policy");
    var wantedFiles = expected.EnumerateArray().Select(row => Path.GetFullPath(Path.Combine(directory,row.GetProperty("relativePngPath").GetString()!))).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Require(wantedFiles.SetEquals(Directory.EnumerateFiles(routeRoot,"*",SearchOption.AllDirectories)), $"{routeName}: output membership differs");
    routes.Add(new { name = routeName, sourceRelativePath = Property(parent,"RelativePath"), supportedCartridges = 1, rejectedCartridges = rejected,
        images = count, bitmapCount, spriteFrameCount = spriteCount, fontAtlasCount = fontCount, childCount = children.Count,
        previewPixels = pixels, pngsWritten = extracted.Item2, outputDirectory = Path.GetRelativePath(output,directory).Replace('\\','/'),
        facadeMetadataFieldsChecked = metadata.Length * count, rowMetadataFieldsChecked = rowMetadata.Length * count,
        spriteAnchorsChecked = spriteAnchors, emptySpritePreviewsChecked = emptySpritePreviews,
        bitmapPrefixPreserved = true, cacheIdentityPreserved = true, cancellationRejected = true });
    totalPreviewPixels += pixels;totalPngs += extracted.Item2;
    Console.WriteLine($"{routeName}: {count} images, {pixels} preview pixels and {extracted.Item2} PNG exports passed.");
}

Require(Invoke(operations,"ClassifyFormat",input)!.ToString() == "GbcImages", "Direct classification differs");
VerifyRoute("direct",ScanOne("ScanArchive",input,0),0);
// Retain a private folder fixture so collection contents cannot affect membership.
var folder = Path.Combine(output,"folder-source");Directory.CreateDirectory(folder);
var folderInput = Path.Combine(folder,Path.GetFileName(input));File.Copy(input,folderInput,false);
Require(HashFile(folderInput) == sourceHash, "Folder fixture differs from source");
var folderParent = ScanOne("ScanDirectory",folder,0);
VerifyRoute("folder",folderParent,0);
// Exercise the source-change guard through the actual Windows operation while
// changing only our private copy. A cached preview must not authorize stale export.
var changedOutput = Path.Combine(output,"changed-source-rejected");
var changedSourceRejected = false;
try
{
    var changed = File.ReadAllBytes(folderInput);changed[0] ^= 1;File.WriteAllBytes(folderInput,changed);
    try { Invoke(operations,"ExtractTextures",folderParent,changedOutput,true,false,false,CancellationToken.None); }
    catch (TargetInvocationException failure) when (failure.InnerException is InvalidDataException) { changedSourceRejected = true; }
    Require(changedSourceRejected && !Directory.Exists(changedOutput), "Changed source admitted or published an output");
}
finally { File.WriteAllBytes(folderInput,File.ReadAllBytes(input)); }
if (archive is not null) VerifyRoute("archive",ScanOne("ScanArchive",archive,2),2);
Require(HashFile(input) == sourceHash && HashFile(folderInput) == sourceHash, "Source cartridge changed");
Require(archive is null || HashFile(archive) == archiveHash, "Source archive changed");
Require(HashFile(reference) == referenceHash, "Independent reference changed");
var report = new { schemaVersion = 2, passed = true, application, input, sourceHash, archiveFixture = archive, archiveHash,
    folderFixture = folderInput, independentReference = reference, independentReferenceSha256 = referenceHash,
    originalsUnchanged = true, changedSourceRejected, actualWindowsTextureCount = count, bitmapCount, spriteFrameCount = spriteCount, fontAtlasCount = fontCount,
    actualWindowsPreviewPixels = totalPreviewPixels, pngsWritten = totalPngs, routes };
File.WriteAllText(Path.Combine(output,"ui-route-verification.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Windows Texture operations: {routes.Count} routes, {totalPreviewPixels} preview pixels and {totalPngs} PNG exports passed.");
