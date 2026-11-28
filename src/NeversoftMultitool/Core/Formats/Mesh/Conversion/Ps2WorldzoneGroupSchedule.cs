// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Orders proved runs from one owner without guessing relationships across unknown draws or owners.</summary>
internal static class Ps2WorldzoneGroupSchedule
{
    /// <summary>Preserves draw objects and raw ordinals; equal-primary draws retain their occurrence order.</summary>
    /// <exception cref="OperationCanceledException">Cancellation was requested before publication.</exception>
    internal static Ps2WorldzonePreparedDraw[] Order(IReadOnlyList<Ps2WorldzonePreparedDraw> draws,
        CancellationToken token)
    {
        var result = new Ps2WorldzonePreparedDraw[draws.Count];
        var start = 0;
        while (start < draws.Count)
        {
            token.ThrowIfCancellationRequested();
            if (draws[start].SubmissionGroup is not { } owner)
            {
                result[start] = draws[start];
                start++;
                continue;
            }
            var end = start + 1;
            while (end < draws.Count && draws[end].SubmissionGroup is { } next &&
                   next.Source == owner.Source && next.Member == owner.Member)
            {
                token.ThrowIfCancellationRequested();
                end++;
            }
            // The loader inserts primaries in table order and keeps equal-priority insertion stable.
            var ordered = Enumerable.Range(start, end - start)
                .OrderBy(index => draws[index].SubmissionGroup!.Value.Priority)
                .ThenBy(index => draws[index].SubmissionGroup!.Value.Slot);
            var destination = start;
            foreach (var index in ordered)
            {
                token.ThrowIfCancellationRequested();
                result[destination++] = draws[index];
            }
            start = end;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }
}
