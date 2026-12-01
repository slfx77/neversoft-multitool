// SPDX-License-Identifier: 0BSD
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Admits the original classes that select and time the source animation tables.</summary>
internal static class ThawAnimationCallerProfile
{
    internal static IReadOnlyDictionary<string, string> ReadAudited(string profile, Func<string, byte[]> readClass,
        CancellationToken token)
    {
        string[] expected = profile switch
        {
            "1.2.67" =>
            [
                "5732a3f3cca0aa2904d89192b023f06f9530d66a972c855e8772bc482d2133f3",
                "c86ab0bec77b80b0402bd4214d015d9c32e5b3f01110958732a3263756ae93e5",
                "f8f1ed25a5bf7acb587615497273a7adb38519bcf4c20529c0c78ec418ee4568",
                "13f735e5f5d7a7f8853813c59094b5b6f6d9a94481d473b967e8d1faa59af01d"
            ],
            "1.0.83" =>
            [
                "200253cf57281a8cadfd69b52d75f9d8e16788b0461769c3bba810cf9a8a0d8f",
                "7cbd3e3323f824a792efca505ec5a16bb5f52967fa5ff1de9fd615efdbdc61c2",
                "f8f1ed25a5bf7acb587615497273a7adb38519bcf4c20529c0c78ec418ee4568",
                "1ea07fcdf86abd722de93a441f6453b83f8f60927a5f3c612175bed0307e3a8d"
            ],
            _ => throw new InvalidDataException("THAW animation caller profile is unverified.")
        };
        string[] names = ["h.class", "a.class", "k.class", "THAW.class"];
        // The audited Motorola revisions differ only in the owner of repaint /
        // serviceRepaints calls; their clock and scheduler instructions match.
        var motorolaMain = profile == "1.2.67"
            ? "2f28c50a1e8be821a0b1f96e94d40da9acbf8fae2389fda5a63e29b5c7899cf4"
            : "054c2f5f2a771ecadc45f1edb80b9e34a7f07af9e5e3c6978c8daba92a7c5bad";
        var result = new Dictionary<string, string>();
        for (var index = 0; index < names.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var hash = Convert.ToHexStringLower(SHA256.HashData(readClass(names[index])));
            if (hash != expected[index] && !(index == 3 && hash == motorolaMain))
            {
                throw new InvalidDataException(
                    $"THAW animation caller {names[index]} differs from its audited {profile} source.");
            }

            result.Add(names[index], hash);
        }

        return result;
    }

    internal static byte[] ReadClass(Stream stream)
    {
        if (stream.Length > 1024 * 1024)
        {
            throw new InvalidDataException("THAW loader exceeds one MiB.");
        }

        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException("THAW loader changed while reading.");
        }

        return data;
    }

    internal static byte[] ReadLooseClass(string directory, string name)
    {
        using var stream = File.OpenRead(Path.Combine(directory, name));
        return ReadClass(stream);
    }

    internal static byte[] ReadArchiveClass(ArchiveAssetSource primary, string name, CancellationToken token)
    {
        var matches = primary.Backend.FindAllByName(name)
            .Where(entry => entry.Directory == primary.Entry.Directory).Take(2).ToArray();
        if (matches is not [{ Size: > 0 and <= 1024 * 1024 } selected])
        {
            throw new InvalidDataException($"THAW animation requires the original {name} beside {primary.EntryName}.");
        }

        using var stream = primary.Backend.FileSystem.OpenRead(selected, token);
        return ReadClass(stream);
    }
}
