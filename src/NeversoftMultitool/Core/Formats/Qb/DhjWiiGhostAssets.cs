// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The original full-body skin and low-resolution board referenced by a Wii ped appearance.</summary>
internal sealed record DhjWiiGhostAssets(string Install, string TextPackage, DhjWiiGhostPart Body, DhjWiiGhostPart Board)
{
    private const string PedParts = "scripts/cas_ped_m.qb.ngc";
    private const string DictionaryScript = "pak/languages/textdict_scripts.qb.ngc";
    private const uint DictionaryType = 0x5D796624;
    private const uint DictionaryAsset = 0xC000DACB;
    private const uint DictionaryArray = 0x0648D715;
    private const uint BodyKey = 0x3CC913BC;
    private const uint BoardKey = 0x6D0B88D5;
    private const uint DescriptorKey = 0x4BB2084E;
    private const string SkinSuffix = ".skin";
    private const string WiiSuffix = ".ngc";

    internal static DhjWiiGhostAssets Read(string qbPackage, IReadOnlyList<QbStructBuffer.Component> appearance,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var install = DhjWiiGhostAppearance.RequireInstallRoot(qbPackage);
        var textPackage = Path.Combine(install, "pak", "languages", "textdict.pak.ngc");
        var names = ReadDictionary(textPackage, token);
        using var source = File.OpenRead(qbPackage);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(source, token);
        var script = DhjWiiGhostAppearance.ReadNamedScript(source, entries, PedParts, 64 * 1024, token);
        var body = ReadPart(install, appearance, BodyKey, "ped_body", script, names, token);
        var board = ReadPart(install, appearance, BoardKey, "ped_board", script, names, token);
        return new(install, textPackage, body, board);
    }

    internal static string[] ReadDictionary(string path, CancellationToken token)
    {
        using var source = File.OpenRead(path);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(source, token);
        if (entries is not [{ PakTypeHash: DictionaryType, PakAssetChecksum: DictionaryAsset } entry]
            || !entry.FullName.Replace('\\', '/').Equals(DictionaryScript, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The original Wii text dictionary has an unexpected script entry.");
        }

        var script = DhjWiiGhostAppearance.ReadSectionedScript(source, entry, DictionaryScript, 512 * 1024, token);
        var table = script.Global(DictionaryArray) ?? throw new InvalidDataException("Missing original Wii text table.");
        return table.Elements().Select(static value => value.Text).ToArray();
    }

    private static DhjWiiGhostPart ReadPart(string install, IReadOnlyList<QbStructBuffer.Component> appearance,
        uint field, string fieldName, Thps3ProQb script, string[] names, CancellationToken token)
    {
        var saved = appearance.Where(component => component.NameChecksum == field).Take(2).ToArray();
        if (saved is not [{ Value: IReadOnlyList<QbStructBuffer.Component> values }])
        {
            throw new InvalidDataException($"The saved appearance does not contain a unique '{fieldName}' part.");
        }
        var descriptor = values.Where(static component => component.NameChecksum == DescriptorKey).Take(2).ToArray();
        if (descriptor is not [{ Value: uint key }])
        {
            throw new InvalidDataException($"The saved '{fieldName}' part has no unique descriptor.");
        }

        var rows = script.RequireGlobal(fieldName).Elements()
            .Where(value => value.Require("desc_id").Key == key).Take(2).ToArray();
        if (rows is not [var row])
        {
            throw new InvalidDataException($"The original '{fieldName}' descriptor {key:X8} is missing or ambiguous.");
        }
        var index = row.Require("mesh").Key;
        if (index >= names.Length)
        {
            throw new InvalidDataException($"The original '{fieldName}' descriptor {key:X8} has an invalid mesh string index.");
        }

        var logical = names[index].Replace('\\', '/');
        var components = logical.Split('/');
        if (components.Length < 2 || !components[0].Equals("models", StringComparison.OrdinalIgnoreCase)
            || !logical.EndsWith(SkinSuffix, StringComparison.OrdinalIgnoreCase)
            || components.Any(static part => part is "" or "." or ".." || part.Contains(':')))
        {
            throw new InvalidDataException($"The original '{fieldName}' descriptor {key:X8} is not a model skin path.");
        }

        var mesh = ResolvePath(install, logical + WiiSuffix, token);
        var texture = ResolvePath(install, logical[..^SkinSuffix.Length] + ".tex" + WiiSuffix, token);
        return new(key, logical, mesh, texture);
    }

    internal static string ResolvePath(string install, string relative, CancellationToken token)
    {
        var current = install;
        var components = relative.Split('/');
        for (var i = 0; i < components.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var children = i == components.Length - 1
                ? Directory.EnumerateFiles(current)
                : Directory.EnumerateDirectories(current);
            var segment = components[i];
            var matches = children.Where(path => Path.GetFileName(path).Equals(segment, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matches is not [var next])
            {
                throw new InvalidDataException($"The original Wii asset '{relative}' is missing or ambiguous.");
            }
            current = next;
        }
        return current;
    }
}

internal sealed record DhjWiiGhostPart(uint Descriptor, string AuthoredPath, string Mesh, string Texture);
