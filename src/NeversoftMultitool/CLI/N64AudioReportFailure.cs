using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>One failed catalog row, retaining legacy ID-before-error JSON property order.</summary>
internal sealed record N64AudioReportFailure(N64RomAudioEntryId Id, string Error);
