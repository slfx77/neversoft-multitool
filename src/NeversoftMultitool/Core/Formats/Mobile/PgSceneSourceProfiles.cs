namespace NeversoftMultitool.Core.Formats.Mobile;

// Generated source gates; typed loading does not confer scene raster approval.
internal static class PgSceneSourceProfiles
{
    private static readonly PgSceneSourceProfile[] Profiles =
        [.. PgSceneSourceProfilesA.Values, .. PgSceneSourceProfilesB.Values];

    internal static PgSceneSourceProfile? FindOriginal(string packageHash) =>
        Profiles.FirstOrDefault(profile => profile.OriginalPackageSha256s.Contains(packageHash, StringComparer.Ordinal));

    internal static PgSceneSourceProfile Find(IReadOnlyDictionary<string, string> classes)
    {
        foreach (var profile in Profiles)
        {
            if (classes.Count == profile.Classes.Count && profile.Classes.All(source =>
                    classes.TryGetValue(source.Entry, out var hash) && hash == source.Sha256))
            {
                return profile;
            }
        }

        throw new InvalidDataException("PG scene: Unknown or incomplete original class profile.");
    }
}
