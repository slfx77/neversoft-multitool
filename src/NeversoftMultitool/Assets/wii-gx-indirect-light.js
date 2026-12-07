// SPDX-License-Identifier: 0BSD

const lookupSize = 64;
const f32 = Math.fround;
const radiansPerDegree = f32(f32(Math.PI) / 180);
const specularStart = 27.658639907836914;
const specularEnd = 31.937440872192383;

export function readWiiIndirectLight(sceneUserData) {
  const state = sceneUserData?.neversoftWiiGxStartupLight;
  if (state?.kind !== 'wii_gx_startup_light') return null;

  const { pitch, heading, ambient, specularPower } = state;
  if (![pitch, heading, ambient, specularPower].every(value =>
    Number.isFinite(value) && Number.isFinite(f32(value)))) return null;
  if (ambient < 0 || ambient > 1 || specularPower < 0 ||
      !Number.isFinite(f32(255 * f32(specularPower)))) return null;
  return { pitch, heading, ambient, specularPower };
}

// These are the rows of the System.Numerics row-vector transform, supplied as
// columns so Three applies the same transform to column vectors.
// JavaScript evaluates trigonometry in binary64 before rounding to binary32.
// The C# runtime's single-precision trig can differ in the last bit.
export function wiiLightMatrix(light) {
  const heading = f32(-f32(light.heading) * radiansPerDegree);
  const pitch = f32(-f32(270 + f32(light.pitch)) * radiansPerDegree);
  const headingCos = f32(Math.cos(heading));
  const headingSin = f32(Math.sin(heading));
  const pitchCos = f32(Math.cos(pitch));
  const pitchSin = f32(Math.sin(pitch));
  return new Float32Array([
    headingCos, headingSin * pitchSin, -headingSin * pitchCos,
    0, pitchCos, pitchSin,
    headingSin, -headingCos * pitchSin, headingCos * pitchCos
  ]);
}

// Binary64 intermediates preserve binary32 products. Exceptionally close
// rounding ties may still differ from MathF.FusedMultiplyAdd, and neither
// implementation reproduces PowerPC's square-root estimate bit for bit.
function multiplyAdd(a, b, c) {
  return f32(a * b + c);
}

function lengthSquared(x, y, z) {
  return f32(multiplyAdd(z, z, f32(x * x)) + f32(y * y));
}

function scaledHalfVector(x, y, z, gain) {
  if ((x === 0 && y === 0 && z === 0) || gain === 0) return [0, 0, 0];
  let scale = f32(gain / f32(Math.sqrt(lengthSquared(x, y, z))));
  if (!Number.isFinite(scale) || scale <= 0) {
    const largest = Math.max(Math.abs(x), Math.abs(y), Math.abs(z));
    x = f32(x / largest);
    y = f32(y / largest);
    z = f32(z / largest);
    scale = f32(gain / f32(Math.sqrt(lengthSquared(x, y, z))));
  }
  return [f32(x * scale), f32(y * scale), f32(z * scale)];
}

function specular(x, y, z, half) {
  const dot = f32(multiplyAdd(x, half[0], f32(y * half[1])) + f32(z * half[2]));
  if (dot <= specularStart) return 0;
  if (dot >= specularEnd) return 255;
  return Math.min(255, Math.max(0, f32(f32(dot * dot) - 765)));
}

function writePixel(pixels, offset, intensity, alpha) {
  pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = intensity;
  pixels[offset + 3] = alpha;
}

// Returns top-down straight RGBA8. R, G and B carry the same diffuse intensity.
// The direction has already been transformed to the original GX lighting space.
export function wiiLookupPixels(light, lightSpaceViewDirection) {
  const ambient = f32(light.ambient);
  const specularLevel = f32(255 * f32(light.specularPower));
  const viewX = f32(lightSpaceViewDirection.x);
  const viewY = f32(lightSpaceViewDirection.y);
  const viewZ = f32(lightSpaceViewDirection.z);
  if (![ambient, specularLevel, viewX, viewY, viewZ].every(Number.isFinite) ||
      ambient < 0 || ambient > 1 || specularLevel < 0) {
    throw new RangeError('Invalid Wii lookup intensity or light-space view direction.');
  }

  const half = scaledHalfVector(viewX, viewY, f32(viewZ + 1), f32(2 * f32(Math.sqrt(specularLevel))));
  const ambientLevel = f32(255 * ambient);
  const diffuseLevel = f32(255 - ambientLevel);
  const step = f32(f32(2.4) / lookupSize);
  const start = f32(-1.2);
  const pixels = new Uint8Array(lookupSize * lookupSize * 4);

  let y = start;
  for (let row = 0; row < lookupSize; row++, y = f32(y + step)) {
    const rowOffset = (lookupSize - 1 - row) * lookupSize * 4;
    const ySquared = f32(y * y);
    let x = start;
    for (let column = 0; column < lookupSize / 2; column++, x = f32(x + step)) {
      const left = rowOffset + column * 4;
      const right = rowOffset + (lookupSize - 1 - column) * 4;
      const radiusSquared = multiplyAdd(x, x, ySquared);
      if (radiusSquared >= 1) {
        writePixel(pixels, left, ambientLevel, 0);
        writePixel(pixels, right, ambientLevel, 0);
        continue;
      }

      // The original pairs share Z while the mirrored X is one step off-center.
      const z = f32(Math.sqrt(f32(1 - radiusSquared)));
      const intensity = Math.min(255, multiplyAdd(diffuseLevel, z, ambientLevel));
      writePixel(pixels, left, intensity, specular(x, y, z, half));
      writePixel(pixels, right, intensity, specular(f32(-x - step), y, z, half));
    }
  }
  return pixels;
}
