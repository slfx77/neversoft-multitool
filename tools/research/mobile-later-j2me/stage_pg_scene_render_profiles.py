"""Stage exact original-package switches for source-verified PG draw variations."""
import json
import pathlib


def main():
    rows = json.loads(pathlib.Path('output/mobile-pg-scene-render-bindings.json').read_text())['variants']
    nokia = [row['package'] for row in rows if row['triangleCall'] and row['triangleCall'][0] == 'com/nokia/mid/ui/DirectGraphics']
    clipped = [row['package'] for row in rows if row['clipColoredRectangleX']]
    repaired = [row['package'] for row in rows if row['rectangleRepair'] != 'none']
    assert (len(rows), len(nokia), len(clipped), len(repaired)) == (76, 5, 2, 1)
    def declaration(name, items):
        return '    private static readonly string[] ' + name + ' =\n    [\n' + ''.join('        ' + json.dumps(item) + ',\n' for item in items) + '    ];\n'
    code = '''namespace NeversoftMultitool.Core.Formats.Mobile;

// Generated source distinctions from the all-class, whole-renderer audit.
// Raster comparison must pass independently before the CLI enables a profile.
internal static class PgSceneRenderProfiles
{
    internal static PgSceneRenderProfile ForOriginal(PgSceneSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.IsKnownOriginalPackage) throw new InvalidDataException("PG scene: Native views require an audited original package.");
        var profile = source.Profile;
        return new(profile.ViewportWidth, profile.ViewportHeight, profile.Projection,
            profile.CachePointChains ? "cached-indexed-triangles" : "direct-triangles",
            profile.CachePointChains ? "cached-images" : NokiaOriginals.Contains(source.PackageSha256, StringComparer.Ordinal)
                ? "com/nokia/mid/ui/DirectGraphics" : "javax/microedition/lcdui/Graphics",
            ClippedOriginals.Contains(source.PackageSha256, StringComparer.Ordinal),
            RepairedOriginals.Contains(source.PackageSha256, StringComparer.Ordinal));
    }
'''
    code += declaration('NokiaOriginals', nokia) + declaration('ClippedOriginals', clipped) + declaration('RepairedOriginals', repaired) + '}\n'
    output = pathlib.Path('output/mobile-pg-all-render-stage/PgSceneRenderProfiles.cs')
    output.parent.mkdir(exist_ok=True)
    output.write_text(code)
    print(json.dumps(dict(originals=len(rows), nokia=len(nokia), clipped=len(clipped), repaired=len(repaired))))


if __name__ == '__main__': main()
