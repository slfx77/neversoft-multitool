// SPDX-License-Identifier: 0BSD

export const wiiIndirectVertexShader = `
#include <common>
#include <logdepthbuf_pars_vertex>

in vec3 _wii_gx_normal;
in vec3 _wii_gx_tangent;
in vec3 _wii_gx_binormal;
in vec4 _psx_color_0;
uniform mat3 wiiToLightSpace;

out vec2 vWiiBase;
out vec2 vWiiTangent;
out vec2 vWiiBinormal;
out vec2 vWiiLookup;
out vec4 vWiiRaster;

void main() {
  vWiiBase = vec2(uv.x, 1.0 - uv.y);
  vWiiTangent = (wiiToLightSpace * _wii_gx_tangent).xy;
  vWiiBinormal = (wiiToLightSpace * _wii_gx_binormal).xy;
  vWiiLookup = 0.5 + 0.5 * (wiiToLightSpace * _wii_gx_normal).xy;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
  // Carry clip W alongside RGB so their quotient is affine in screen space.
  // UVs retain ordinary perspective interpolation.
  vWiiRaster = vec4(_psx_color_0.rgb, 1.0) * gl_Position.w;
  #include <logdepthbuf_vertex>
}`;

export const wiiIndirectFragmentShader = `
#include <logdepthbuf_pars_fragment>

uniform sampler2D wiiBase;
uniform sampler2D wiiAuxiliary;
uniform sampler2D wiiLookup;
uniform ivec2 wiiIndirectScale;
uniform int wiiMatrixShift;
uniform int wiiBaseMaxMip;
uniform int wiiAuxMaxMip;

in vec2 vWiiBase;
in vec2 vWiiTangent;
in vec2 vWiiBinormal;
in vec2 vWiiLookup;
in vec4 vWiiRaster;
layout(location = 0) out vec4 wiiFragmentColor;

ivec2 wiiSigned24(ivec2 value) {
  return (value << 8) >> 8;
}

ivec2 wiiFixed(vec2 texels) {
  return wiiSigned24(ivec2(texels * 128.0));
}

ivec4 wiiFetch(sampler2D image, ivec2 xy, ivec2 size, int level, bool clampToEdge) {
  xy = clampToEdge ? clamp(xy, ivec2(0), size - 1) : xy & (size - 1);
  // The uploads retain NMT image row order, which is reversed from GX's T axis.
  xy.y = size.y - 1 - xy.y;
  return ivec4(texelFetch(image, xy, level) * 255.0 + 0.5);
}

ivec4 wiiBilinear(sampler2D image, ivec2 coordinate, int level, bool clampToEdge) {
  ivec2 fixedPoint = (coordinate >> level) - 64;
  ivec2 corner = fixedPoint >> 7;
  ivec2 weights = fixedPoint & 127;
  ivec2 size = textureSize(image, level);
  ivec4 upper = (128 - weights.x) * wiiFetch(image, corner, size, level, clampToEdge)
              + weights.x * wiiFetch(image, corner + ivec2(1, 0), size, level, clampToEdge);
  ivec4 lower = (128 - weights.x) * wiiFetch(image, corner + ivec2(0, 1), size, level, clampToEdge)
              + weights.x * wiiFetch(image, corner + ivec2(1, 1), size, level, clampToEdge);
  return ((128 - weights.y) * upper + weights.y * lower) >> 14;
}

float wiiFootprint(vec2 texels) {
  // The unperturbed numerator and reciprocal W are affine screen-space planes.
  // Evaluate the top-left, right and lower samples of the same 2x2 WebGL block.
  float reciprocalW = gl_FragCoord.w;
  vec2 numerator = texels * reciprocalW;
  vec2 numeratorX = dFdx(numerator);
  vec2 numeratorY = dFdy(numerator);
  float reciprocalWX = dFdx(reciprocalW);
  float reciprocalWY = dFdy(reciprocalW);
  vec2 parity = mod(floor(gl_FragCoord.xy), 2.0);
  vec2 offset = vec2(-parity.x, 1.0 - parity.y);
  vec2 numerator00 = numerator + offset.x * numeratorX + offset.y * numeratorY;
  float reciprocalW00 = reciprocalW + offset.x * reciprocalWX + offset.y * reciprocalWY;
  vec2 uv00 = numerator00 / reciprocalW00;
  vec2 uv10 = (numerator00 + numeratorX) / (reciprocalW00 + reciprocalWX);
  vec2 uv01 = (numerator00 - numeratorY) / (reciprocalW00 - reciprocalWY);
  vec2 delta = max(abs(uv10 - uv00), abs(uv01 - uv00));
  return max(delta.x, delta.y);
}

int wiiLod16(float footprint, int bias16, int maxMip) {
  int maxLod16 = maxMip * 16;
  if (isnan(footprint) || isinf(footprint)) return maxLod16;
  return clamp((floatBitsToInt(footprint) >> 19) - 127 * 16 + bias16, 0, maxLod16);
}

ivec4 wiiAuxiliarySample(ivec2 coordinate, int lod16) {
  int level = lod16 >> 4;
  int fraction = lod16 & 15;
  ivec4 lower = wiiBilinear(wiiAuxiliary, coordinate, level, false);
  if (fraction == 0) return lower;
  ivec4 upper = wiiBilinear(wiiAuxiliary, coordinate, level + 1, false);
  return ((16 - fraction) * lower + fraction * upper) >> 4;
}

ivec3 wiiProduct(ivec3 a, ivec3 c, int scale) {
  return min(ivec3(255), (scale * a * (c + (c >> 7)) + 128) >> 8);
}

void main() {
  #include <logdepthbuf_fragment>
  vec2 baseTexels = vWiiBase * vec2(textureSize(wiiBase, 0));
  vec2 auxiliarySize = vec2(textureSize(wiiAuxiliary, 0));
  float footprint = wiiFootprint(baseTexels);
  // Base is linear within a nearest mip, bias -1. IA8 is trilinear, bias +0.5.
  int baseLevel = (wiiLod16(footprint, -16, wiiBaseMaxMip) + 8) >> 4;
  int auxiliaryLod = wiiLod16(footprint, 8, wiiAuxMaxMip);
  ivec2 baseCoord = wiiFixed(baseTexels);
  ivec3 diffuse = wiiBilinear(wiiBase, baseCoord, baseLevel, false).rgb;
  ivec4 bump = wiiAuxiliarySample(baseCoord >> wiiIndirectScale, auxiliaryLod);
  ivec2 tangent = wiiFixed(vWiiTangent * auxiliarySize);
  ivec2 binormal = wiiFixed(vWiiBinormal * auxiliarySize);
  ivec2 tangentOffset = ((tangent * (bump.a - 128)) >> 8) >> wiiMatrixShift;
  ivec2 binormalOffset = ((binormal * (bump.b - 128)) >> 8) >> wiiMatrixShift;
  ivec2 lookupCoord = wiiSigned24(wiiFixed(vWiiLookup * 64.0) + tangentOffset + binormalOffset);
  ivec4 light = wiiBilinear(wiiLookup, lookupCoord, 0, true);

  ivec3 raster = ivec3(clamp((vWiiRaster.rgb / vWiiRaster.w) * 128.0, 0.0, 255.0));
  ivec3 prelit = wiiProduct(raster, ivec3(255), 2);
  ivec3 modulated = wiiProduct(diffuse, prelit, 2);
  ivec3 highlight = wiiProduct(ivec3(25), ivec3(light.a), 1);
  ivec3 rgb = min(ivec3(255), wiiProduct(modulated, ivec3(light.r), 1) + highlight);
  wiiFragmentColor = linearToOutputTexel(sRGBTransferEOTF(vec4(vec3(rgb) / 255.0, 1.0)));
}`;
