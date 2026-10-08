namespace NeversoftMultitool;

/// <summary>Retains one original parent occurrence and its index in the captured batch.</summary>
/// <param name="Batch">The immutable caller options and complete preflight input set.</param>
/// <param name="Index">The original batch ordinal.</param>
/// <param name="Starting">Queues the existing processing-row update after preflight succeeds.</param>
internal sealed record AudioConverterTabConversionInput(AudioConverterTabConversionBatch Batch, int Index, Action Starting)
{
    /// <summary>The exact row whose decoder inputs remain retained by the caller.</summary>
    internal AudioFileEntry Entry => Batch.Entries[Index];
}
