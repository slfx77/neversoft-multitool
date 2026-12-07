// SPDX-License-Identifier: 0BSD
import * as THREE from './three/three.module.min.js';
import { prepareWiiCoverageMips } from './psp-authored-mips.js';

const maxPngBytes = 8 * 1024 * 1024;
const index = value => Number.isInteger(value) && value >= 0 && value <= 0x7fffffff;

function readSampler(value, mode0) {
  if (!index(value?.texture) || !index(value.mipChain) || value.mode0 !== mode0 ||
      ![0x3000, 0x4000, 0x5000].includes(value.mode1)) return null;
  return { texture: value.texture, mipChain: value.mipChain, maxMip: value.mode1 >>> 12 };
}

function readDescriptor(material) {
  const map = material?.map;
  const value = material?.userData?.neversoftWiiGxIndirectInputs;
  if (!map?.isTexture || !map.source || map.channel !== 0 || map.flipY !== false ||
      material.transparent || material.alphaTest !== 0 ||
      value?.kind !== 'wii_gx_indirect_inputs' || value.runtimeLightingRequired !== true ||
      value.lightingLookupChecksum !== 0xAA49E0D7) return null;
  const { scaleS, scaleT, matrixScale } = value;
  if (!Number.isInteger(matrixScale) || matrixScale < 15 || matrixScale > 17 ||
      !((scaleS === 0 && scaleT === 0) || (scaleS === 1 && scaleT === 1 && matrixScale === 15))) return null;
  const base = readSampler(value.base, 0x01C0B5);
  const auxiliary = readSampler(value.auxiliary, 0x0020D5);
  if (!base || !auxiliary) return null;
  const key = [scaleS, scaleT, matrixScale, base.texture, base.mipChain, base.maxMip,
    auxiliary.texture, auxiliary.mipChain, auxiliary.maxMip].join('/');
  return { key, scaleS, scaleT, matrixScale, base, auxiliary };
}

function embeddedPng(json, textureIndex) {
  if (!index(textureIndex)) return null;
  const texture = json.textures?.[textureIndex];
  if (!index(texture?.source) || (texture.extensions && Object.keys(texture.extensions).length)) return null;
  const image = json.images?.[texture.source];
  if (image?.mimeType !== 'image/png' || image.uri !== undefined || !index(image.bufferView)) return null;
  const byteLength = json.bufferViews?.[image.bufferView]?.byteLength;
  if (!index(byteLength) || byteLength < 57 || byteLength > maxPngBytes) return null;
  return { source: texture.source, bufferView: image.bufferView, byteLength };
}

function chainLibrary(value) {
  const unique = new Map();
  if (value?.version !== 1 || !Array.isArray(value.chains) || value.chains.length > 4096) return unique;
  const seen = new Set();
  for (const entry of value.chains) {
    if (!index(entry?.id)) continue;
    if (seen.has(entry.id)) unique.delete(entry.id);
    else unique.set(entry.id, entry);
    seen.add(entry.id);
  }
  return unique;
}

function isRgbaPng(level) {
  const png = level?.png;
  if (typeof png !== 'string' || png.length < 40 || png.length > Math.ceil(maxPngBytes / 3) * 4) return false;
  try {
    const header = atob(png.slice(0, 40));
    // The exported IA8 light input carries independent intensity and alpha bytes.
    // Shared mip preparation validates the complete PNG and decodes straight RGBA.
    return header.charCodeAt(24) === 8 && header.charCodeAt(25) === 6;
  } catch {
    return false;
  }
}

async function matchesMipZero(parser, image, png) {
  try {
    if (png.length !== Math.ceil(image.byteLength / 3) * 4) return false;
    const raw = await parser.getDependency('bufferView', image.bufferView);
    if (!(raw instanceof ArrayBuffer) || raw.byteLength !== image.byteLength) return false;
    const binary = atob(png);
    const bytes = new Uint8Array(raw);
    return binary.length === bytes.length && bytes.every((byte, i) => byte === binary.charCodeAt(i));
  } catch {
    return false;
  }
}

function prepareSampler(texture, isBase) {
  texture.colorSpace = THREE.NoColorSpace;
  texture.format = THREE.RGBAFormat;
  texture.type = THREE.UnsignedByteType;
  texture.premultiplyAlpha = false;
  texture.wrapS = texture.wrapT = THREE.RepeatWrapping;
  texture.magFilter = THREE.LinearFilter;
  texture.minFilter = isBase ? THREE.LinearMipmapNearestFilter : THREE.LinearMipmapLinearFilter;
  texture.needsUpdate = true;
}

/** Prepares scene-owned indirect texture inputs for the GX inspection shader. */
export async function prepareWiiIndirectTextures(gltf, options = {}) {
  const isCurrent = options.isCurrent ?? (() => true);
  const states = new Map();
  let mips;
  const handle = {
    get(material) {
      const descriptor = readDescriptor(material);
      if (!descriptor) return null;
      const entry = states.get(material.map.source);
      return entry?.image === material.map.image ? entry?.descriptors.get(descriptor.key) ?? null : null;
    },
    dispose() {
      states.clear();
      mips?.dispose();
      mips = undefined;
    }
  };
  const { scene, parser } = gltf;
  if (!isCurrent() || !parser?.json || !parser.associations) return handle;
  const chains = chainLibrary(scene.userData?.neversoftWiiCoverageMipChains);
  const candidates = new Set();
  scene.traverse(object => {
    if (!object.isMesh) return;
    for (const material of Array.isArray(object.material) ? object.material : [object.material]) {
      if (material?.userData?.neversoftWiiGxIndirectInputs) candidates.add(material);
    }
  });

  const proxies = new Map();
  const definitions = new Set();
  const comparisons = new Map();
  async function validate(input, image) {
    const chain = chains.get(input.mipChain);
    if (!image || !Array.isArray(chain?.levels) || chain.levels.length !== input.maxMip + 1 ||
        !isRgbaPng(chain.levels[0]) || !chain.levels.every(isRgbaPng)) return null;
    const id = image.bufferView + '/' + chain.id;
    if (!comparisons.has(id)) comparisons.set(id, matchesMipZero(parser, image, chain.levels[0].png));
    return await comparisons.get(id) ? chain : null;
  }

  function proxy(map, chain, maxMip, isBase) {
    const id = chain.id + '/' + isBase;
    if (!proxies.has(id)) {
      const material = { map, userData: {
        neversoftWiiCoverageMipChain: chain.id,
        neversoftWiiGxCoverage: { kind: 'wii_gx_coverage', maxMip }
      } };
      proxies.set(id, { material, original: map, isBase });
      definitions.add(chain);
    }
    return proxies.get(id);
  }

  const admitted = [];
  for (const material of candidates) {
    if (!isCurrent()) return handle;
    const state = readDescriptor(material);
    if (!state) continue;
    const map = material.map;
    const image = map.image;
    const jmat = parser.json.materials?.[parser.associations.get(material)?.materials];
    const mapInfo = jmat?.pbrMetallicRoughness?.baseColorTexture;
    if (!mapInfo || (jmat.alphaMode ?? 'OPAQUE') !== 'OPAQUE' || (mapInfo.texCoord ?? 0) !== 0 ||
        mapInfo.extensions?.KHR_texture_transform) continue;
    const baseImage = embeddedPng(parser.json, state.base.texture);
    const mapImage = embeddedPng(parser.json, mapInfo.index);
    const loaded = embeddedPng(parser.json, parser.associations.get(map)?.textures);
    if (!baseImage || baseImage.source !== mapImage?.source || baseImage.source !== loaded?.source) continue;
    const auxiliaryImage = embeddedPng(parser.json, state.auxiliary.texture);
    const base = await validate(state.base, baseImage);
    if (!isCurrent()) return handle;
    if (!base || image?.width !== base.levels[0].width || image.height !== base.levels[0].height) continue;
    const auxiliary = await validate(state.auxiliary, auxiliaryImage);
    if (!auxiliary || material.map !== map) continue;
    admitted.push({ source: map.source, image, state, base: proxy(map, base, state.base.maxMip, true),
      auxiliary: proxy(map, auxiliary, state.auxiliary.maxMip, false) });
  }
  if (!isCurrent() || !admitted.length) return handle;

  // The private proxies reuse mip decoding and cleanup without borrowing or
  // replacing a material's portable glTF texture.
  const root = { traverse(visit) { for (const { material } of proxies.values()) visit({ material }); } };
  mips = await prepareWiiCoverageMips(root, { version: 1, chains: [...definitions] }, options);
  if (!isCurrent()) { handle.dispose(); return handle; }
  for (const { material, original, isBase } of proxies.values()) {
    if (material.map !== original) prepareSampler(material.map, isBase);
  }
  for (const { source, image, state, base, auxiliary } of admitted) {
    if (base.material.map === base.original || auxiliary.material.map === auxiliary.original) continue;
    if (source.data !== image) continue;
    if (!states.has(source)) states.set(source, { image, descriptors: new Map() });
    states.get(source).descriptors.set(state.key, {
      base: base.material.map,
      auxiliary: auxiliary.material.map,
      baseMaxMip: state.base.maxMip,
      auxiliaryMaxMip: state.auxiliary.maxMip,
      scaleS: state.scaleS,
      scaleT: state.scaleT,
      matrixScale: state.matrixScale
    });
  }
  if (!states.size) handle.dispose();
  return handle;
}
