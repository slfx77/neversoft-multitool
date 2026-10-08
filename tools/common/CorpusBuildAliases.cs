using System.Text.Json;

namespace NeversoftMultitool.Tools;

/// <summary>Resolves historical build names using the optional, private CorpusTool profile.</summary>
internal sealed class CorpusBuildAliases
{
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    internal static CorpusBuildAliases LoadDefault()
    {
        var configured = Environment.GetEnvironmentVariable("NEVERSOFT_CORPUS_PROFILE");
        if (!string.IsNullOrWhiteSpace(configured)) return Load(configured);
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
                return Load(Path.Combine(directory.Parent!.FullName, "CorpusTool", "profiles", "NeversoftMultitool.json"));
        }
        return new CorpusBuildAliases();
    }

    internal static CorpusBuildAliases Load(string profilePath)
    {
        var result = new CorpusBuildAliases();
        if (!File.Exists(profilePath)) return result;
        using var stream = File.OpenRead(profilePath);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
        });
        var root = document.RootElement;
        var naming = root.TryGetProperty("naming", out var templates) ? templates : default;
        foreach (var build in root.GetProperty("builds").EnumerateArray())
        {
            var date = Text(build, "date");
            var template = Text(naming, date == null ? "undated" : "dated") ??
                (date == null ? "{game} ({platform} - {kind})" : "{game} ({date}, {platform} - {kind})");
            var name = template.Replace("{game}", Text(build, "game") ?? "", StringComparison.Ordinal)
                .Replace("{date}", date ?? "", StringComparison.Ordinal)
                .Replace("{platform}", Text(build, "platform") ?? "", StringComparison.Ordinal)
                .Replace("{kind}", Text(build, "kind") ?? "", StringComparison.Ordinal);
            name = new string(name.Select(character => IsInvalid(character) ? '_' : character).ToArray()).TrimEnd('.', ' ');
            var variant = Text(build, "variant");
            if (!string.IsNullOrEmpty(variant))
            {
                if (!char.IsAsciiLetterOrDigit(variant[0]) || !char.IsAsciiLetterOrDigit(variant[^1]) ||
                    variant.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
                    throw new InvalidDataException("Invalid corpus build variant.");
                name = name.EndsWith(')') ? $"{name[..^1]}; {variant})" : $"{name} ({variant})";
            }
            ValidateName(name);
            Add(name, name);
            if (build.TryGetProperty("previousNames", out var previousNames))
                foreach (var previous in previousNames.EnumerateArray()) Add(previous.GetString()!, name);
        }
        return result;

        void Add(string previous, string canonical)
        {
            ValidateName(previous);
            if (result._names.TryGetValue(previous, out var existing) && existing != canonical)
                throw new InvalidDataException("Ambiguous corpus build alias: " + previous);
            result._names[previous] = canonical;
        }
    }

    internal string ResolveName(string name)
    {
        ValidateName(name);
        return _names.GetValueOrDefault(name, name);
    }

    internal IEnumerable<string> NamesFor(string name)
    {
        var canonical = ResolveName(name);
        return new[] { canonical, name }.Concat(_names.Where(pair => pair.Value == canonical).Select(pair => pair.Key))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal string ResolveDirectory(string buildsRoot, string name) => NamesFor(name)
        .Select(candidate => Path.Combine(buildsRoot, candidate)).FirstOrDefault(Directory.Exists)
        ?? Path.Combine(buildsRoot, ResolveName(name));

    private static string? Text(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static bool IsInvalid(char character) => char.IsControl(character) || "\\/:*?\"<>|".Contains(character);

    private static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Any(IsInvalid) || name.EndsWith('.') || name.EndsWith(' '))
            throw new InvalidDataException("Corpus build names must be single directory names.");
    }
}
