namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Which encoding a <c>tricks.bin</c> uses for opcodes.</summary>
public enum TricksDialect
{
    /// <summary>Retail: 1-byte opcode, unaligned 16-bit operands.</summary>
    ByteOpcode,

    /// <summary>2000-3-29 THPS2 prototype: 16-bit opcode, 2-byte aligned.</summary>
    HalfwordOpcode
}
