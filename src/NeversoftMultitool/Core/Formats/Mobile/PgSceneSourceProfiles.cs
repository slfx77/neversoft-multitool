namespace NeversoftMultitool.Core.Formats.Mobile;

// Generated source gates; typed loading does not confer scene raster approval.
internal static class PgSceneSourceProfiles
{
    internal static PgSceneSourceProfile Find(IReadOnlyDictionary<string, string> classes)
    {
        foreach (var profile in Profiles)
            if (classes.Count == profile.Classes.Count && profile.Classes.All(source =>
                    classes.TryGetValue(source.Entry, out var hash) && hash == source.Sha256)) return profile;
        throw new InvalidDataException("PG scene: Unknown or incomplete original class profile.");
    }
    private static readonly PgSceneSourceProfile[] Profiles = [.. PgSceneSourceProfilesA.Values, .. PgSceneSourceProfilesB.Values];
}

public sealed record PgSceneSourceProfile(string RevisionSha256, IReadOnlyList<string> OriginalPackageSha256s,
    PgSceneBindings Bindings, int ViewportWidth, int ViewportHeight, int Projection, bool CachePointChains,
    bool ReleaseUnrequestedImages, bool PreloadAllImages, PgSceneSourceMethod SelectedAreaLoader,
    PgSceneSourceMethod SceneRenderer, IReadOnlyList<PgSceneSourceClass> Classes);
public sealed record PgSceneSourceMethod(string ClassEntry, string ClassSha256, string Name, string Descriptor, string MethodSha256);
public sealed record PgSceneSourceClass(string Entry, string Sha256);
