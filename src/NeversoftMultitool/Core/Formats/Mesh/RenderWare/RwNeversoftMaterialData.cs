using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains the complete known material-owned AF01 serialization, independently of native admission.</summary>
/// <param name="Header0">First original header word; not a format version.</param>
/// <param name="Header1">Second original header word.</param>
/// <param name="Header2">Third original header word.</param>
/// <param name="Header3">Fourth original header word.</param>
/// <param name="PassHeader0">First byte of the original pass-object header.</param>
/// <param name="PassHeader1">Second byte of that header.</param>
/// <param name="PassHeader2">Original flags copied into the material by the game reader.</param>
/// <param name="PassHeader3">Fourth uninterpreted header byte.</param>
/// <param name="Slot0">First serialized slot; its presence alone does not establish an active draw.</param>
/// <param name="Slot1">Second serialized slot; its presence alone does not establish an active draw.</param>
internal sealed record RwNeversoftMaterialData(uint Header0, uint Header1, uint Header2, uint Header3,
    byte PassHeader0, byte PassHeader1, byte PassHeader2, byte PassHeader3,
    RwNeversoftMaterialPass Slot0, RwNeversoftMaterialPass Slot1);

/// <summary>Retains the four original RGBA words and the whole GS ALPHA word without blend approximations.</summary>
/// <param name="Color0">RGBA bytes at runtime slot offset8, least-significant byte first.</param>
/// <param name="Color1">RGBA bytes at runtime slot offset12.</param>
/// <param name="Color2">RGBA bytes at runtime slot offset16.</param>
/// <param name="Color3">RGBA bytes at runtime slot offset20.</param>
/// <param name="GsAlpha">All64 original register bits, including reserved/unsupported values.</param>
/// <param name="Texture">The complete optional texture branch, or null for the original absent marker.</param>
internal sealed record RwNeversoftMaterialPass(uint Color0, uint Color1, uint Color2, uint Color3,
    ulong GsAlpha, RwNeversoftPassTexture? Texture);

/// <summary>Retains the texture branch and its disabled or authored animation parameters without evaluating them.</summary>
/// <param name="Flags0">First original texture-branch byte.</param>
/// <param name="Flags1">Second original texture-branch byte.</param>
/// <param name="Name">Original texture name, including its suffix.</param>
/// <param name="MaskName">Original separate mask name.</param>
/// <param name="Sampler">Complete original RW filter/addressing word.</param>
/// <param name="Plugin">Optional bounded texture-owned AF01 declaration; distinct from the material plugin.</param>
/// <param name="AnimationFlags">Original animation/environment byte; nonzero values require separate admission.</param>
/// <param name="Parameters0">First four source floats in serialized order.</param>
/// <param name="Parameters1">Last four source floats in serialized order.</param>
internal sealed record RwNeversoftPassTexture(byte Flags0, byte Flags1, string Name, string MaskName,
    RwTextureSampler Sampler, RwNeversoftTextureWords? Plugin, byte AnimationFlags,
    Vector4 Parameters0, Vector4 Parameters1);

/// <summary>Copies the seven exact texture-owned AF01 words without assigning unproved semantics.</summary>
/// <param name="Word0">Original word0.</param><param name="Word1">Original word1.</param>
/// <param name="Word2">Original word2.</param><param name="Word3">Original word3.</param>
/// <param name="Word4">Original word4.</param><param name="Word5">Original word5.</param>
/// <param name="Word6">Original word6.</param>
internal sealed record RwNeversoftTextureWords(uint Word0, uint Word1, uint Word2, uint Word3,
    uint Word4, uint Word5, uint Word6);
