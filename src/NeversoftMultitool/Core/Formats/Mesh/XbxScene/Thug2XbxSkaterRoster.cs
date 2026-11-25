// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The THUG2 skater profiles registered by the game and their original frontend selection metadata.</summary>
internal static class Thug2XbxSkaterRoster
{
    internal sealed record Name(uint Key, string Text);

    internal sealed record Profile(Name Identity, string DisplayName, Name Family, Name Appearance, Name Stance,
        Name? SelectIcon, Name? UnlockFlag, bool IsPro, bool IsMale, bool Hidden, bool IsSecret, bool OpensPedMenu,
        int ProfileIndex, int? MenuIndex)
    {
        internal string Id => Identity.Text;
        internal uint Key => Identity.Key;
    }

    internal static IReadOnlyList<Profile> Read(AssetSource profileSource, AssetSource shopSource, CancellationToken token)
    {
        var profileFile = Parse(profileSource, token);
        var profiles = new Thps3ProQb(profileFile, token);
        var shop = new Thps3ProQb(Parse(shopSource, token), token);
        RequireIteration(profiles, "init_pro_skaters", "ForEachIn", "master_skater_list", "AddSkaterProfile");
        RequireIteration(shop, "create_select_skater_hmenu", "ForEachSkaterProfile", null, "select_skater_menu_add_hmenu_items");
        RequireHiddenGuard(shop);
        var chooser = ReadPedMenuOwner(shop);
        var entries = new List<Profile>();
        var keys = new HashSet<uint>();
        var menuIndex = 0;
        foreach (var row in profiles.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            var identity = LocalName(row.Require("name"), profileFile);
            var displayName = row.Require("display_name").Text;
            if (!keys.Add(identity.Key) || string.IsNullOrWhiteSpace(displayName))
            {
                throw profiles.Bad("Ambiguous or unnamed registered skater.");
            }
            var hidden = HasFlag(row, "not_in_frontend");
            var secret = HasFlag(row, "is_secret");
            var icon = OptionalName(row.Field("select_icon"), profileFile);
            var unlock = OptionalName(row.Field("unlock_flag"), profileFile);
            if ((!hidden && icon is null) || (secret && unlock is null))
            {
                throw profiles.Bad($"Incomplete frontend fields for '{identity.Text}'.");
            }
            entries.Add(new Profile(identity, displayName, LocalName(row.Require("skater_family"), profileFile),
                LocalName(row.Require("default_appearance"), profileFile), LocalName(row.Require("stance"), profileFile),
                icon, unlock, row.Require("is_pro").Boolean, row.Require("is_male").Boolean, hidden, secret,
                identity.Key == chooser, entries.Count, hidden ? null : menuIndex++));
        }
        if (!entries.Any(entry => entry.OpensPedMenu && !entry.Hidden))
        {
            throw shop.Bad("The frontend's secret-skater chooser has no registered visible profile.");
        }
        return entries.AsReadOnly();
    }

    private static QbFile Parse(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Parse(source.ReadBytes(), source.DisplayName, token);
    }

    internal static QbFile Parse(byte[] data, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var qb = QbFile.ParseLegacyFastBranches(data, name);
        token.ThrowIfCancellationRequested();
        if (qb.Tokens.LastOrDefault() is not { Type: QbTokenType.EndOfFile } eof || eof.Offset != data.Length - 1)
        {
            throw new InvalidDataException($"Incomplete THUG2 script '{name}'.");
        }
        return qb;
    }

    private static bool HasFlag(Thps3ProQb.Value row, string flag)
    {
        var key = QbChecksum.HashLower(flag);
        var present = false;
        foreach (var field in row.Fields())
        {
            if (field.Key.Key != key)
            {
                continue;
            }
            if (present || field.Data.HasValue)
            {
                throw row.Source.Bad($"Invalid presence flag '{flag}'.");
            }
            present = true;
        }
        return present;
    }

    private static Name? OptionalName(Thps3ProQb.Value? value, QbFile file) =>
        value is { } name ? LocalName(name, file) : null;

    private static Name LocalName(Thps3ProQb.Value value, QbFile file) =>
        file.LocalNames.TryGetValue(value.Key, out var text) && !string.IsNullOrWhiteSpace(text)
            && QbChecksum.HashLower(text) == value.Key
            ? new Name(value.Key, text) : throw new InvalidDataException($"Missing original name 0x{value.Key:X8} in '{file.FileName}'.");

    private static ReadOnlySpan<QbToken> Function(Thps3ProQb script, string name) =>
        (script.Function(QbChecksum.HashLower(name)) ?? throw script.Bad($"Missing function '{name}'.")).Span;

    // The profile script registers each master row in order. The shop consumes that same order through its callback.
    private static void RequireIteration(Thps3ProQb script, string function, string command, string? list, string callback)
    {
        var tokens = Function(script, function);
        for (var i = 0; i < tokens.Length; i++)
        {
            var at = i + 1;
            if (!Thps3ProQb.Named(tokens[i], command)
                || (list is not null && (at >= tokens.Length || !Thps3ProQb.Named(tokens[at++], list))))
            {
                continue;
            }
            if (at + 2 < tokens.Length && Thps3ProQb.Named(tokens[at], "do") && tokens[at + 1].Type == QbTokenType.Equals
                && Thps3ProQb.Named(tokens[at + 2], callback))
            {
                return;
            }
        }
        throw script.Bad($"Missing original '{callback}' registration in '{function}'.");
    }

    private static void RequireHiddenGuard(Thps3ProQb shop)
    {
        var tokens = Function(shop, "select_skater_menu_add_hmenu_items");
        for (var i = 0; i + 4 < tokens.Length; i++)
        {
            if (tokens[i].Type == QbTokenType.KeywordIf && Thps3ProQb.Named(tokens[i + 1], "GotParam")
                && Thps3ProQb.Named(tokens[i + 2], "not_in_frontend") && tokens[i + 3].Type == QbTokenType.KeywordReturn
                && tokens[i + 4].Type == QbTokenType.KeywordEndIf)
            {
                return;
            }
        }
        throw shop.Bad("Missing original frontend visibility guard.");
    }

    // Read the ID used in the choose handler's name comparison before it opens the secondary selection menu.
    private static uint ReadPedMenuOwner(Thps3ProQb shop)
    {
        var tokens = Function(shop, "select_skater_hmenu_choose");
        uint? owner = null;
        for (var i = 0; i + 12 < tokens.Length; i++)
        {
            if (tokens[i].Type != QbTokenType.KeywordIf || tokens[i + 1].Type != QbTokenType.OpenParenth
                || tokens[i + 2].Type != QbTokenType.Arg || !Thps3ProQb.Named(tokens[i + 3], "name")
                || tokens[i + 4].Type != QbTokenType.Equals || tokens[i + 5].Type != QbTokenType.Name
                || tokens[i + 6].Type != QbTokenType.CloseParenth || tokens[i + 7].Type != QbTokenType.KeywordIf
                || tokens[i + 8].Type != QbTokenType.KeywordNot || !Thps3ProQb.Named(tokens[i + 9], "GotParam")
                || !Thps3ProQb.Named(tokens[i + 10], "choose_ped") || !Thps3ProQb.Named(tokens[i + 11], "goto")
                || !Thps3ProQb.Named(tokens[i + 12], "MakeSelectPedMenu"))
            {
                continue;
            }
            if (owner.HasValue)
            {
                throw shop.Bad("Ambiguous secret-skater menu owner.");
            }
            owner = tokens[i + 5].NameChecksum;
        }
        return owner ?? throw shop.Bad("Missing secret-skater menu owner.");
    }
}
