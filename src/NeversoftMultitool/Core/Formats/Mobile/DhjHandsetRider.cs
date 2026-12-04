// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>One named ordinary rider in a source-qualified Downhill Jam J2ME package.</summary>
/// <param name="Id">Stable original model stem used for selection, independent of the display name.</param>
/// <param name="Name">The rider's display name.</param>
/// <param name="Member">Exact slash-separated MBAC package member; its same-stem MTRA supplies action zero.</param>
/// <param name="FrameCount">
/// The unchanged MTRA action-zero FrameCount field. The source evaluator admits frames zero through this value,
/// inclusive; it is not a duration in seconds or a deduplicated pose count.
/// </param>
internal sealed record DhjHandsetRider(string Id, string Name, string Member, int FrameCount);
