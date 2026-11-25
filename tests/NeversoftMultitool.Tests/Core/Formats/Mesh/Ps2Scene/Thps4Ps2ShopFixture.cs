// SPDX-License-Identifier: 0BSD
using System.Text;
using System.Text.RegularExpressions;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene;

/// <summary>Independent small QB declarations and package carriers; payloads deliberately stop before model parsing.</summary>
internal sealed class Thps4Ps2ShopFixture : IDisposable
{
    internal string Root { get; } = Directory.CreateTempSubdirectory("nmt-ps2-shop-").FullName;
    internal string Data => Path.Combine(Root, "SKATE4");
    internal string Profile => Path.Combine(Data, "scripts", "skater_profile.qb");
    internal string Wad => Path.Combine(Root, "SKATE4.WAD");
    internal string Pre => Path.Combine(Data, "pre", "qb.pre");
    internal Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["scripts/skater_profile.qb"] = Qb("""
            master_skater_list = [
              { name = hawk display_name = "Tony Hawk" is_pro default_appearance = appearance_hawk stance = goofy }
              { name = jango display_name = "Jango Fett" is_secret default_appearance = appearance_jango stance = regular }
            ]
            """),
        ["scripts/cas_skater_m.qb"] = Qb("""
            appearance_jango = { body = { desc_id = jango_body } board = { desc_id = hover } deck_graphic = { desc_id = jango_deck } }
            appearance_hawk = { body = { desc_id = hawk_body } board = { desc_id = hover } }
            body = [ { desc_id = jango_body mesh = "models/skater_secret/skater_Jango.skin" }
                     { desc_id = hawk_body mesh = "models/skater_m/body_hawk.skin" } ]
            board = [ { desc_id = hover mesh = "models/skater_m/board_hover.skin" no_griptape } ]
            """),
        ["scripts/decks.qb"] = Qb("""
            deck_graphic = [ { desc_id = jango_deck skater = jango with = "textures/boards/jangoB01" common_deck_graphic_params } ]
            common_deck_graphic_params = { in = board replace = "CS_NH_board_default.png" }
            """),
        ["scripts/skateshop.qb"] = Qb("""
            script SkateshopAI
            SwitchOnBoard
            switch <name>
            case editskater_male
            case editskater_female
            case jango
            PlayAnim Anim = Idle_Jango
            case hawk
            PlayAnim Anim = Idle_Hawk
            endswitch
            endscript
            """),
        ["scripts/allanims.qb"] = Qb("""
            script animload_skateshop
            LoadAnim name = "anims/skateshop/Idle_Jango.ska" descChecksum = Idle_Jango
            LoadAnim name = "anims/skateshop/Idle_Hawk.ska" descChecksum = Idle_Hawk
            endscript
            script animload_human
            LoadAnim name = "anims/skater_basics/Default.ska" descChecksum = default
            endscript
            """),
        ["scripts/skeleton.qb"] = Qb("""
            script skeletonload_all
            LoadSkeleton name = "skeletons/human.ske" human
            endscript
            """),
        ["models/skater_secret/skater_Jango.skin.ps2"] = [1, 2, 3],
        ["models/skater_secret/skater_Jango.tex.ps2"] = [4, 5, 6],
        ["models/skater_secret/skater_Jango.cas.ps2"] = [7, 8, 9],
        ["models/skater_m/board_hover.skin.ps2"] = [10, 11, 12],
        ["models/skater_m/board_hover.tex.ps2"] = [13, 14, 15],
        ["models/skater_m/board_hover.cas.ps2"] = [16, 17, 18],
        ["textures/boards/jangoB01.img.ps2"] = [19, 20, 21],
        ["skeletons/human.ske"] = [22, 23, 24],
        ["anims/skater_basics/Default.ska.ps2"] = [25, 26, 27],
        ["anims/skateshop/Idle_Jango.ska.ps2"] = [28, 29, 30],
        ["anims/skateshop/Idle_Hawk.ska.ps2"] = [37, 38, 39],
        ["anims/standardkeyQ.bin"] = [31, 32, 33],
        ["anims/standardkeyT.bin"] = [34, 35, 36]
    };

    internal void WriteLoose()
    {
        foreach (var (name, bytes) in Files)
        {
            Write(Path.Combine(Data, name), bytes);
        }
    }

    internal void WritePackages(bool wad, bool duplicateProfile = false)
    {
        var members = new List<(string Name, byte[] Payload)>();
        foreach (var group in Files.GroupBy(pair => Package(pair.Key)))
        {
            var entries = group.Select(pair => (pair.Key, pair.Value)).ToList();
            if (duplicateProfile && group.Key == "qb")
            {
                entries.Add(("scripts/skater_profile.qb", Files["scripts/skater_profile.qb"]));
            }
            var pre = SingleInputArchiveFixture.Pre(entries.ToArray());
            var name = "pre/" + group.Key + ".pre";
            if (wad)
            {
                members.Add((name, pre));
            }
            else
            {
                Write(Path.Combine(Data, name), pre);
            }
        }
        if (!wad)
        {
            return;
        }
        using var stream = new MemoryStream();
        var index = new List<(string, uint, uint)>();
        foreach (var (name, bytes) in members)
        {
            index.Add((name, checked((uint)stream.Position), checked((uint)bytes.Length)));
            stream.Write(bytes);
        }
        Write(Wad, stream.ToArray());
        Write(Path.ChangeExtension(Wad, ".HED"), WadRetainedArchiveFixture.ThugIndex(index.ToArray()));
    }

    private static string Package(string path)
    {
        if (path.StartsWith("scripts/", StringComparison.Ordinal))
        {
            return "qb";
        }
        if (path.StartsWith("skeletons/", StringComparison.Ordinal))
        {
            return "skeletons";
        }
        if (path.StartsWith("anims/standardkey", StringComparison.Ordinal))
        {
            return "Bits";
        }
        if (path.StartsWith("anims/skateshop/", StringComparison.Ordinal))
        {
            return "skateshop";
        }
        if (path.StartsWith("anims/", StringComparison.Ordinal))
        {
            return "anims";
        }
        return path.EndsWith(".cas.ps2", StringComparison.Ordinal) ? "casfiles" : "skaterparts";
    }

    internal static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static byte[] Qb(string text)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(text, "\"[^\"]*\"|<[A-Za-z_]+>|[A-Za-z_]+|[={}\\[\\]]", RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            var value = match.Value;
            if (value.StartsWith('"'))
            {
                writer.Write((byte)QbTokenType.String);
                var bytes = Encoding.ASCII.GetBytes(value[1..^1]);
                writer.Write(bytes.Length + 1);
                writer.Write(bytes);
                writer.Write((byte)0);
                continue;
            }
            var type = value switch
            {
                "=" => QbTokenType.Equals,
                "{" => QbTokenType.StartStruct,
                "}" => QbTokenType.EndStruct,
                "[" => QbTokenType.StartArray,
                "]" => QbTokenType.EndArray,
                "script" => QbTokenType.KeywordScript,
                "endscript" => QbTokenType.KeywordEndScript,
                "switch" => QbTokenType.KeywordSwitch,
                "endswitch" => QbTokenType.KeywordEndSwitch,
                "case" => QbTokenType.KeywordCase,
                _ => QbTokenType.Name
            };
            if (value.StartsWith('<'))
            {
                writer.Write((byte)QbTokenType.Arg);
                value = value[1..^1];
            }
            writer.Write((byte)type);
            if (type == QbTokenType.Name)
            {
                writer.Write(QbChecksum.HashLower(value));
                names.Add(value);
            }
        }
        foreach (var name in names)
        {
            writer.Write((byte)QbTokenType.ChecksumName);
            writer.Write(QbChecksum.HashLower(name));
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write((byte)0);
        }
        writer.Write((byte)QbTokenType.EndOfFile);
        return stream.ToArray();
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
