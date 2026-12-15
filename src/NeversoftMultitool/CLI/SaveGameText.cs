// SPDX-License-Identifier: 0BSD

using System.Text;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using Slfx77.Multitool.Core.Localization;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.CLI;

/// <summary>Writes a save as short lines of a label and a value: what it is, its sizes, and a line for each thing it holds.</summary>
internal static class SaveGameText
{
    /// <summary>Writes the lines.</summary>
    internal static string Write(string file, SaveGameContent content, IStringCatalog catalog)
    {
        var text = new StringBuilder();
        Line("File", file);
        if (content.Name is { } name)
        {
            Line("Game", name.Game is { } game ? $"{game} ({name.Serial})" : name.Serial);
        }

        if (content.Kind is { } kind)
        {
            Line("Kind", catalog.GetString($"CLI.SaveGame.Kind.{kind}"));
        }

        if (content.Header is { } header)
        {
            Line("Version", header.Version, header.DataBytes);
            Line("Sizes", content.Bytes, NeversoftSaveHeader.Bytes, header.SummaryBytes,
                header.DataBytes - header.SummaryBytes - NeversoftSaveHeader.Bytes, content.Bytes - header.DataBytes);
        }

        if (content is { Header: not null, Save: null })
        {
            Line("Unnamed");
        }

        if (content.Scripts is { } scripts)
        {
            Line("Names", scripts.NamesPath);
        }

        if (content.Save is { } save)
        {
            Line("Sections", string.Join(", ", save.Data.Select(field => Name(field.NameChecksum))));
        }

        if (content.Park is { } park)
        {
            var map = park.Map;
            Line("Park", map.Name, map.Width, map.Length, map.Theme);
            Line("Counts", map.Pieces.Count, map.Gaps.Count, park.Rails.Count, park.Goals.Count);
        }

        if (content.Graphic is { } graphic)
        {
            Line("Graphic", graphic.Layers.Count);
        }

        foreach (var (_, skater) in content.Skaters)
        {
            Line("Skater", skater.Choices.Count(choice => choice.Models.Count > 0), skater.Choices.Count, skater.Sizes.Count);
        }

        if (content.Goals.Count > 0)
        {
            Line("Goals", content.Goals.Count(goal => goal.IsBeaten), content.Goals.Count, content.Goals.Count(goal => goal.IsLocked));
        }

        foreach (var definition in content.Definitions ?? [])
        {
            Line(definition.Kind == QbItemKind.Script ? "Script" : "Value", Name(definition.Name), definition.File);
        }

        return text.ToString();

        void Line(string key, params object?[] arguments) =>
            text.Append(CliHelp.Format(catalog, $"CLI.SaveGame.Text.{key}", arguments)).Append('\n');
    }

    private static string Name(uint checksum) => QbChecksum.TryResolve(checksum) ?? QbStructJson.Hex(checksum);
}
