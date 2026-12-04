// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Media.IO;
using SceneDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Owns a qualified Downhill Jam J2ME package and its named authored tracks and ordinary riders.</summary>
/// <remarks>Use each catalog from one operation at a time. Read source inputs after building the selected content.</remarks>
internal sealed class DhjLevelCatalog : IDisposable
{
    private const string TrackDirectory = "data/3d";
    private const int MaximumTracks = 64;
    private const string ProfileMarker = "bi.class";
    private const string RiderTexture = "data/3d/misc/skaters_and_decks.bmp";

    private static readonly (string Id, string Name)[] RiderBindings =
    [
        ("tony", "Tony Hawk"), ("ammon", "Ammon"), ("gunnar", "Gunnar"),
        ("kyla", "Kyla"), ("mackenzie", "Mackenzie")
    ];

    // These original caller classes supplement the already qualified level/model-loading profile.
    // See mobile-dhj-animation.md and the independent DhjAnimationPoses.json rider bindings.
    private static readonly IReadOnlyDictionary<string, string> RiderSourceProfile =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x.class"] = "8580a5dff735956a8b1ae205c449dacdae4b3bd417b5bf42bf715ca0c040bf0c",
            ["bf.class"] = "721a37cbac20b51adabc6db77cda41a2697eebd8786d9ef423918f19661ffa39",
            ["az.class"] = "9efc514e7aa29597d1ff324698b0824acfa771aa4f2421e0023d86a783a42dfb"
        };

    private static readonly IReadOnlyDictionary<string, string> SourceProfile =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProfileMarker] = "0f37158b605c700276b24fc14acc64ef958b853d74a4f49887770f0e2b059d03",
            ["bu.class"] = "122cb4071cf21b5953c3ce155b559f89f0566cff4e40102e2348f14748583420",
            ["ct.class"] = "bdd966fcfeefe6e8ec754b87d89343c66d25d17146dfd1d0eef4a532b68a4074",
            ["am.class"] = "31ebbe5ab9c070ea3d106c4ebb76439a474b5994b66908590a5e248c708af628",
            ["f.class"] = "dd32b22713cc1fd593e873f9e78411fa9c754ae956926e01d947cf9b8e42fadf",
            ["bk.class"] = "f719d3ddf02f148c7e7272e94e508763aadb1bb9599eeae4c03c710a00c615cd",
            ["af.class"] = "6802336e6c22da8c2c03ae4bda54add8a4377838d07e63f0a2639d5cc0aaa8b5",
            ["da.class"] = "d72f985a07147f879fbc0366c3ae5241055942fbfcd14ee537e14f41061ad628"
        };

    private readonly string _sourcePath;
    private readonly Func<string, CancellationToken, byte[]?> _read;
    private readonly ZipArchive? _archive;
    private readonly CancellationToken _catalogCancellation;
    private IReadOnlyList<DhjHandsetRider>? _riders;
    private bool _disposed;

    private DhjLevelCatalog(string sourcePath, IReadOnlyList<string> tracks, IEnumerable<string> sourceInputs,
        Func<string, CancellationToken, byte[]?> read, ZipArchive? archive, CancellationToken catalogCancellation)
    {
        _sourcePath = sourcePath;
        _read = read;
        _archive = archive;
        _catalogCancellation = catalogCancellation;
        Tracks = tracks;
        SourceInputs = sourceInputs;
    }

    internal IReadOnlyList<string> Tracks { get; }

    /// <summary>Gets the five named ordinary riders after validating their original model/action and atlas bindings.</summary>
    /// <remarks>
    /// Qualification uses the existing package reader and the opening operation's cancellation token. It is lazy so
    /// level-only operations do not require rider assets. The returned collection owns only immutable descriptors;
    /// all loose files read during qualification also enter <see cref="SourceInputs" />.
    /// </remarks>
    internal IReadOnlyList<DhjHandsetRider> Riders
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _catalogCancellation.ThrowIfCancellationRequested();
            return _riders ??= ReadRiders(_catalogCancellation);
        }
    }

    internal static bool MatchesTrack(string member, string selection) =>
        member.Equals(selection, StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileName(member).Equals(selection, StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileNameWithoutExtension(member).Equals(selection, StringComparison.OrdinalIgnoreCase);

    /// <summary>The original JAR or paths read from the extracted package, for export alias checks.</summary>
    internal IEnumerable<string> SourceInputs { get; }

    internal static DhjLevelCatalog? TryOpen(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        if (File.Exists(path) && Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return TryOpenJar(path, token);
        }

        var root = File.Exists(Path.Combine(path, ProfileMarker)) ? path : Path.Combine(path, "Contents");
        var directory = Path.Combine(root, TrackDirectory);
        if (!File.Exists(Path.Combine(root, ProfileMarker)) || !Directory.Exists(directory))
        {
            return null;
        }

        var sources = new HashSet<string>(StringComparer.Ordinal);
        var members = Directory.EnumerateFiles(directory, "*.track")
            .Select(file => TrackDirectory + "/" + Path.GetFileName(file));
        return Qualify(root, members, sources, ReadFile, null, token);

        byte[]? ReadFile(string member, CancellationToken readToken)
        {
            readToken.ThrowIfCancellationRequested();
            var file = GetLoosePath(root, member);
            if (!File.Exists(file))
            {
                return null;
            }
            sources.Add(file);
            using var stream = File.OpenRead(file);
            return SourceFileRead.ReadToEndBytes(stream, DhjTrackFile.MaximumBytes, readToken);
        }
    }

    internal DhjSceneGeometryWriter.Result Build(string member, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureTrack(member);
        var data = _read(member, token) ?? throw new FileNotFoundException(member);
        var track = DhjTrackFile.Parse(data, token);
        return DhjSceneGeometryWriter.Build(track, Path.GetFileNameWithoutExtension(member),
            resource => _read(resource, token), token);
    }

    internal string GetPhysicalSourcePath(string member)
    {
        EnsureTrack(member);
        return _archive is null ? GetLoosePath(_sourcePath, member) : _sourcePath;
    }

    /// <summary>Gets the selected rider's loose MBAC path or its owning original JAR.</summary>
    /// <param name="rider">An exact qualified descriptor, including its source action frame count.</param>
    /// <returns>The physical input whose aliases must not be overwritten by export.</returns>
    internal string GetPhysicalRiderPath(DhjHandsetRider rider)
    {
        EnsureRider(rider);
        return _archive is null ? GetLoosePath(_sourcePath, rider.Member) : _sourcePath;
    }

    /// <summary>Builds one named rider using its original model, action-zero table and shared indexed atlas.</summary>
    /// <param name="rider">An exact qualified descriptor from this source profile.</param>
    /// <param name="frame">An inclusive source frame in zero through FrameCount, or null for static model rest.</param>
    /// <param name="token">Cancels source reads, parsing and geometry/texture preparation.</param>
    /// <returns>An owned portable document with original coordinates, normals and texture bounds, and counterclockwise fronts.</returns>
    /// <remarks>
    /// Null does not invent a gameplay opening clip. The retained animation evidence establishes explicit source-frame
    /// evaluation, while first-visible activation and gameplay clip transitions remain outside that evidence.
    /// Only the returned triangle indices change winding from MBAC clockwise to portable counterclockwise fronts;
    /// per-corner authored normals and UVs remain attached to their original vertices.
    /// Read <see cref="SourceInputs" /> after this call to include every loose model/action/atlas alias.
    /// </remarks>
    internal ModelDocument BuildRider(DhjHandsetRider rider, int? frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureRider(rider);
        if (frame is { } selected && (selected < 0 || selected > rider.FrameCount))
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "Select a source frame in the rider's inclusive action range.");
        }

        var (model, actions) = ReadRiderSource(rider, token);
        var texture = MascotCapsuleTexture.Parse(ReadRequired(RiderTexture, token));
        token.ThrowIfCancellationRequested();
        var document = frame is { } sourceFrame
            ? MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, sourceFrame, rider.Name, texture,
                token: token)
            : MascotCapsuleGeometryWriter.BuildDocument(model, rider.Name, texture, token: token);
        foreach (var mesh in document.Meshes)
        {
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                var indices = primitive.Indices;
                for (var index = 0; index < indices.Length; index += 3)
                {
                    if ((index & 1023) == 0)
                    {
                        token.ThrowIfCancellationRequested();
                    }
                    (indices[index + 1], indices[index + 2]) = (indices[index + 2], indices[index + 1]);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return document;
    }

    /// <summary>Reads an editable original-action rig using the selected simulation loop's source clock.</summary>
    internal SceneDocument BuildRiderRig(DhjHandsetRider rider, string simulationLoop, int first, int? last,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureRider(rider);
        var (model, actions) = ReadRiderSource(rider, token);
        var texture = MascotCapsuleTexture.Parse(ReadRequired(RiderTexture, token));
        var animation = DhjRiderRigAnimation.Create(actions, rider.Name, simulationLoop, first, last, token);
        return DhjRiderRig.Build(model, texture, animation, rider.Name, _sourcePath + "|" + rider.Member, token);
    }

    /// <summary>Rejects unknown descriptors before they can address arbitrary package members.</summary>
    /// <param name="rider">The exact selected source descriptor.</param>
    private void EnsureRider(DhjHandsetRider rider)
    {
        ArgumentNullException.ThrowIfNull(rider);
        if (!Riders.Contains(rider))
        {
            throw new ArgumentException("The selected rider is not in this qualified DHJ catalog.", nameof(rider));
        }
    }

    /// <summary>Qualifies only the known rider bindings without enumerating another package inventory.</summary>
    /// <param name="token">The catalog-opening operation's cancellation token.</param>
    /// <returns>Five copied descriptors published only after complete source admission.</returns>
    private IReadOnlyList<DhjHandsetRider> ReadRiders(CancellationToken token)
    {
        foreach (var profile in RiderSourceProfile)
        {
            token.ThrowIfCancellationRequested();
            var bytes = ReadRequired(profile.Key, token);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != profile.Value)
            {
                throw new InvalidDataException($"Unsupported DHJ rider source revision: {profile.Key}");
            }
        }

        _ = MascotCapsuleTexture.Parse(ReadRequired(RiderTexture, token));
        var riders = new DhjHandsetRider[RiderBindings.Length];
        for (var index = 0; index < RiderBindings.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var (id, name) = RiderBindings[index];
            var member = $"data/3d/misc/{id}.mbac";
            var (_, actions) = ReadRiderSource(member, token);
            riders[index] = new DhjHandsetRider(id, name, member, actions.Actions[0].FrameCount);
        }

        token.ThrowIfCancellationRequested();
        return Array.AsReadOnly(riders);
    }

    /// <summary>Parses a bounded original MBAC/MTRA pair and requires the single matching action-zero skeleton.</summary>
    /// <param name="member">One already qualified ordinary rider MBAC member.</param>
    /// <param name="token">Cancels both package reads and parsers.</param>
    /// <returns>Owned model and action data; no open stream or borrowed archive data escapes.</returns>
    private (MascotCapsuleModel Model, MascotCapsuleActionTable Actions) ReadRiderSource(string member,
        CancellationToken token)
    {
        var model = MascotCapsuleModel.Parse(ReadRequired(member, token), token);
        var actionMember = Path.ChangeExtension(member, ".mtra").Replace('\\', '/');
        var actions = MascotCapsuleActionTable.Parse(ReadRequired(actionMember, token), token);
        if (actions.Actions.Length != 1 || actions.BoneCount != model.Bones.Length)
        {
            throw new InvalidDataException($"DHJ rider {member} requires one action with the model's exact bone count.");
        }

        token.ThrowIfCancellationRequested();
        return (model, actions);
    }

    private (MascotCapsuleModel Model, MascotCapsuleActionTable Actions) ReadRiderSource(DhjHandsetRider rider,
        CancellationToken token)
    {
        var source = ReadRiderSource(rider.Member, token);
        if (source.Actions.Actions[0].FrameCount != rider.FrameCount)
        {
            throw new InvalidDataException("The selected DHJ rider action changed after catalog qualification.");
        }

        return source;
    }

    /// <summary>Reads a required member through the existing four-MiB package bound and source-alias tracker.</summary>
    /// <param name="member">The selected contained member.</param>
    /// <param name="token">Cancels the existing loose or archive reader.</param>
    /// <returns>Owned member bytes.</returns>
    private byte[] ReadRequired(string member, CancellationToken token) =>
        _read(member, token) ?? throw new FileNotFoundException("Missing DHJ rider source", member);

    private void EnsureTrack(string member)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Tracks.Contains(member, StringComparer.Ordinal))
        {
            throw new FileNotFoundException("Missing selected track", member);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _archive?.Dispose();
        _disposed = true;
    }

    internal static Dictionary<string, string> ValidateSourceProfile(Func<string, byte[]?> read)
    {
        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var profile in SourceProfile)
        {
            var bytes = read(profile.Key) ?? throw new FileNotFoundException("Missing source-profile class", profile.Key);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (hash != profile.Value)
            {
                throw new InvalidDataException($"Unsupported DHJ source revision: {profile.Key}");
            }
            classes.Add(profile.Key, hash);
        }
        return classes;
    }

    private static DhjLevelCatalog? TryOpenJar(string path, CancellationToken token)
    {
#pragma warning disable CA2000 // The returned catalog owns the archive. The finally block retires it on every other path.
        var archive = ZipFile.OpenRead(path);
#pragma warning restore CA2000
        DhjLevelCatalog? catalog = null;
        try
        {
            var members = JarArchive.GetFileList(archive).ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            token.ThrowIfCancellationRequested();
            if (!members.ContainsKey(ProfileMarker))
            {
                return null;
            }
            catalog = Qualify(path, members.Keys.Where(IsTrack), [path], ReadArchiveMember, archive, token);
            return catalog;

            byte[]? ReadArchiveMember(string member, CancellationToken readToken)
            {
                readToken.ThrowIfCancellationRequested();
                if (!members.TryGetValue(member, out var entry))
                {
                    return null;
                }
                if (entry.Size > DhjTrackFile.MaximumBytes)
                {
                    throw new InvalidDataException("DHJ scene member exceeds four MiB");
                }
                return JarArchive.ReadEntry(archive, entry, readToken);
            }
        }
        finally
        {
            if (catalog is null)
            {
                archive.Dispose();
            }
        }
    }

    private static bool IsTrack(string member) =>
        member.StartsWith(TrackDirectory + "/", StringComparison.Ordinal) &&
        member.IndexOf('/', TrackDirectory.Length + 1) < 0 &&
        member.EndsWith(".track", StringComparison.OrdinalIgnoreCase);

    private static string GetLoosePath(string root, string member) =>
        ArchiveExtractionPath.GetContainedPath(root, member, "DHJ scene source");

    private static DhjLevelCatalog? Qualify(string sourcePath, IEnumerable<string> members, IEnumerable<string> sources,
        Func<string, CancellationToken, byte[]?> readMember, ZipArchive? archive, CancellationToken token)
    {
        var menu = members.Take(MaximumTracks + 1).Order(StringComparer.Ordinal).ToArray();
        token.ThrowIfCancellationRequested();
        if (menu.Length == 0)
        {
            return null;
        }
        if (menu.Length > MaximumTracks)
        {
            throw new InvalidDataException("Expected at most 64 Downhill Jam tracks.");
        }
        ValidateSourceProfile(member => readMember(member, token));
        token.ThrowIfCancellationRequested();
        return new DhjLevelCatalog(sourcePath, menu, sources, readMember, archive, token);
    }
}
