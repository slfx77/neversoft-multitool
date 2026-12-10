// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One sheet of the Spider-Man character viewer's bio file.</summary>
/// <param name="Id">The section name: a model file's stem for a character, a costume's own name for a costume.</param>
/// <param name="Costume">Whether the sheet is one of the costume sheets, which follow the character sheets.</param>
/// <param name="Fields">The labelled fields in file order.</param>
internal sealed record SpiderManPsxBio(string Id, bool Costume, IReadOnlyList<SpiderManPsxBioField> Fields);

/// <summary>One labelled field of a bio sheet.</summary>
/// <param name="Label">The label without its colon, such as "Name", "Bio" or "First Appearance".</param>
/// <param name="Lines">The value's lines as the game breaks them.</param>
internal sealed record SpiderManPsxBioField(string Label, IReadOnlyList<string> Lines);
