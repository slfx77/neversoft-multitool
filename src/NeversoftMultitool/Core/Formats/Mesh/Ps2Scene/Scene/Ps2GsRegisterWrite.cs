namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

/// <summary>An authored GS A+D write, including the complete register-address word.</summary>
/// <param name="Register">The unmodified A+D address word.</param>
/// <param name="Value">The unmodified register value.</param>
public readonly record struct Ps2GsRegisterWrite(ulong Register, ulong Value);
