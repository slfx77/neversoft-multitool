// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.CLI;

/// <summary>Lists and exports the original Downhill Jam handset tracks by their resource names.</summary>
internal static class DhjLevelExportCommand
{
    private const string TrackDirectory = "data/3d";
    private const int MaximumMemberBytes = 4 * 1024 * 1024;

    internal static bool TryRun(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(path) && Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(path);
            var members = JarArchive.GetFileList(archive).ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            if (!members.ContainsKey("bi.class"))
            {
                return false;
            }
            return Run(members.Keys.Where(IsTrack), ReadArchiveMember, [path], name, options, invocation, token);

            byte[]? ReadArchiveMember(string member)
            {
                token.ThrowIfCancellationRequested();
                if (!members.TryGetValue(member, out var entry))
                {
                    return null;
                }
                if (entry.Size > MaximumMemberBytes)
                {
                    throw new InvalidDataException("DHJ scene member exceeds four MiB");
                }
                return JarArchive.ReadEntry(archive, entry, token);
            }
        }

        var root = File.Exists(Path.Combine(path, "bi.class")) ? path : Path.Combine(path, "Contents");
        var directory = Path.Combine(root, TrackDirectory);
        if (!File.Exists(Path.Combine(root, "bi.class")) || !Directory.Exists(directory))
        {
            return false;
        }
        var sources = new HashSet<string>(StringComparer.Ordinal);
        var tracks = Directory.EnumerateFiles(directory, "*.track")
            .Select(file => TrackDirectory + "/" + Path.GetFileName(file));
        return Run(tracks, ReadFile, sources, name, options, invocation, token);

        byte[]? ReadFile(string member)
        {
            token.ThrowIfCancellationRequested();
            var file = ArchiveExtractionPath.GetContainedPath(root, member, "DHJ scene source");
            if (!File.Exists(file))
            {
                return null;
            }
            sources.Add(file);
            using var stream = File.OpenRead(file);
            return SourceFileRead.ReadToEndBytes(stream, MaximumMemberBytes, token);
        }
    }

    private static bool IsTrack(string member) =>
        member.StartsWith(TrackDirectory + "/", StringComparison.Ordinal) &&
        member.IndexOf('/', TrackDirectory.Length + 1) < 0 &&
        member.EndsWith(".track", StringComparison.OrdinalIgnoreCase);

    private static bool Run(IEnumerable<string> tracks, Func<string, byte[]?> read, IEnumerable<string> sources,
        string? name, LevelMeshCommand.ExportOptions options, InvocationConfiguration invocation, CancellationToken token)
    {
        var menu = tracks.Take(65).Order(StringComparer.Ordinal).ToArray();
        if (menu.Length == 0)
        {
            return false;
        }
        if (menu.Length > 64)
        {
            throw new InvalidDataException("Expected at most 64 Downhill Jam tracks.");
        }
        DhjSceneCommand.ValidateSourceProfile(read);
        if (name is null)
        {
            foreach (var member in menu)
            {
                token.ThrowIfCancellationRequested();
                var stem = Path.GetFileNameWithoutExtension(member);
                invocation.Output.WriteLine($"{stem}\t{stem}\t{member}");
            }
            return true;
        }

        if (!MeshExportCliOptions.TryParseFormat(options.Format, out var format))
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.Format"));
        }
        if (!options.IncludeLevelObjects || options.IncludeCollisionOverlay)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshLevel.DhjSceneLayers"));
        }
        var matches = menu.Where(member => member.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(member).Equals(name, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(member).Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
        }
        if (matches.Length > 1)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Ambiguous", name, string.Join(", ", matches)));
        }
        var trackMember = matches[0];
        var data = read(trackMember) ?? throw new FileNotFoundException(trackMember);
        var track = DhjTrackFile.Parse(data, token);
        var trackStem = Path.GetFileNameWithoutExtension(trackMember);
        var scene = DhjSceneGeometryWriter.Build(track, trackStem, read, token);
        var skyStem = trackStem + "_sky";

        var inputs = SourceSafeOutputFile.PrepareSources(sources, token);
        foreach (var stem in new[] { trackStem, skyStem })
        {
            if (format is MeshOutputFormat.Glb or MeshOutputFormat.Both)
            {
                inputs.RejectAliases(Path.Combine(options.Directory, stem + ".glb"));
            }
            if (format is MeshOutputFormat.Blend or MeshOutputFormat.Both)
            {
                inputs.RejectAliases(Path.Combine(options.Directory, stem + ".blend"));
            }
        }
        Export(scene.Scene, trackStem);
        Export(scene.Sky, skyStem);
        return true;

        void Export(ModelDocument document, string stem)
        {
            var request = new MeshExportRequest
            {
                OutputDirectory = options.Directory,
                OutputStem = stem,
                Format = format,
                BlenderHelperPath = options.BlenderHelper,
                CancellationToken = token
            };
            MeshExportCliOptions.ExecuteWithInputRetirement(() => ModelExportOperations.Execute(document, request,
                result =>
                {
                    foreach (var file in result.OutputPaths)
                    {
                        invocation.Output.WriteLine(file);
                    }
                    foreach (var warning in result.Warnings)
                    {
                        invocation.Error.WriteLine(warning);
                    }
                }));
        }
    }
}
