namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps2SpriteArtService
{
    public const int VramBytes = 16384;

    /// <summary>Applies only explicit completed transfers to a copy of the supplied two-bank VRAM state.</summary>
    public static VramSnapshot MaterializeVram(ReadOnlySpan<byte> vram, IEnumerable<Transfer> transfers,
        CancellationToken token = default)
    {
        if (vram.Length != VramBytes)
        {
            throw new ArgumentException("Materialization requires both complete 8 KiB VRAM banks", nameof(vram));
        }

        return MaterializeVram(new VramSnapshot(vram.ToArray(), []), transfers, token);
    }

    public static VramSnapshot MaterializeVram(VramSnapshot previous, IEnumerable<Transfer> transfers,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(transfers);
        token.ThrowIfCancellationRequested();
        var bytes = previous.CopyBytes();
        var complete = previous.CompleteUploads.ToList();
        var count = 0;
        foreach (var transfer in transfers)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(transfer);
            if (++count > 4096)
            {
                throw new InvalidDataException("THPS2 materialization exceeds its ordered transfer bound");
            }

            if (transfer.VramBank > 1 || transfer.Bytes.Count != OutputBytes || transfer.DestinationAddress != 0x8000)
            {
                throw new InvalidDataException("Invalid THPS2 body artwork transfer");
            }

            var start = transfer.VramBank * 8192;
            for (var i = 0; i < transfer.Bytes.Count; i++)
            {
                bytes[start + i] = transfer.Bytes[i];
            }

            // Every body packet covers the same 512-byte window in its selected bank.
            // A later packet replaces its ownership even if the payload bytes happen to match.
            complete.RemoveAll(old => old.VramBank == transfer.VramBank);
            complete.Add(transfer);
        }

        token.ThrowIfCancellationRequested();
        return new VramSnapshot(bytes, complete);
    }

    public sealed class VramSnapshot
    {
        private readonly byte[] _bytes;

        internal VramSnapshot(byte[] bytes, IEnumerable<Transfer> uploads)
        {
            _bytes = (byte[])bytes.Clone();
            Data = Array.AsReadOnly(_bytes);
            CompleteUploads = Array.AsReadOnly(uploads.ToArray());
            Sha256 = Hash(_bytes);
        }

        public IReadOnlyList<byte> Data { get; }
        public IReadOnlyList<Transfer> CompleteUploads { get; }
        public string Sha256 { get; }

        public byte[] CopyBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }
}
