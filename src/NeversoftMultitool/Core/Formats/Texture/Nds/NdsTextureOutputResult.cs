namespace NeversoftMultitool.Core.Formats.Texture.Nds;

/// <summary>Output accounting for a validated DS texture bank, without retaining source or decoded buffers.</summary>
/// <param name="Written">Records whose PNG was successfully written.</param>
/// <param name="Missing">Records for which the caller's companion reader returned null.</param>
/// <param name="Unsupported">Malformed or unsupported records skipped by the requested recovery policy.</param>
internal readonly record struct NdsTextureOutputResult(int Written, int Missing, int Unsupported);
