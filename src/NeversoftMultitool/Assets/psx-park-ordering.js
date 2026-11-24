// r170's transparent list already contains projected z, groupOrder, renderOrder
// and object id. Only the split retail terrain faces carry original OT corners.
function validFace(source) {
  return source && Array.isArray(source.corners)
    && (source.corners.length === 9 || source.corners.length === 12)
    && source.corners.every(Number.isFinite)
    && Number.isSafeInteger(source.bias)
    && Number.isSafeInteger(source.objectIndex) && source.objectIndex >= 0
    && Number.isSafeInteger(source.faceIndex) && source.faceIndex >= 0;
}

export function createPsxParkOrdering(root, verifiedPark) {
  if (verifiedPark !== true) return null;
  const faces = new WeakMap();
  let hasFaces = false;
  function register(node, inherited) {
    const source = node.userData.neversoftPsxOrderingFace;
    let face = inherited;
    if (source !== undefined) {
      face = validFace(source) ? { node, source, frame: -1, bucket: 0, z: 0 } : null;
    }
    // GLTFLoader may put the tagged node extras on a Group containing
    // multiple primitive meshes. The authored corners are local to that node.
    if (face && node.isMesh) {
      faces.set(node, face);
      hasFaces = true;
    }
    for (const child of node.children) register(child, face);
  }
  register(root, null);
  if (!hasFaces) return null;

  let frame = 0;
  let camera = null;
  function projectedDepth(face) {
    if (face.frame === frame) return face.z;
    const world = face.node.matrixWorld.elements;
    const view = camera.matrixWorldInverse.elements;
    // Row 2 of view * world, including translation. The renderer updates
    // both world matrices before sorting its render list.
    const x = view[2] * world[0] + view[6] * world[1] + view[10] * world[2];
    const y = view[2] * world[4] + view[6] * world[5] + view[10] * world[6];
    const z = view[2] * world[8] + view[6] * world[9] + view[10] * world[10];
    const offset = view[2] * world[12] + view[6] * world[13] + view[10] * world[14] + view[14];
    const corners = face.source.corners;
    let farthest = -Infinity;
    for (let i = 0; i < corners.length; i += 3) {
      farthest = Math.max(farthest, -(x * corners[i] + y * corners[i + 1] + z * corners[i + 2] + offset));
    }
    // RTPS writes a saturated, signed IR3 before the engine adds its OT bias.
    const ir3 = Math.max(-32768, Math.min(32767, Math.floor(farthest * 2.25)));
    const biased = ir3 + face.source.bias;
    const bucket = Math.floor(Math.min(16383, Math.max(0, biased)) / 4);
    // One depth for the whole bucket keeps ties transitive with stock items.
    // Project its midpoint into the same NDC units as WebGLRenderList.z.
    face.bucket = bucket;
    const depth = (bucket * 4 + 2) / 2.25;
    const p = camera.projectionMatrix.elements;
    face.z = (p[14] - p[10] * depth) / (p[15] - p[11] * depth);
    face.frame = frame;
    return face.z;
  }

  function compare(a, b) {
    if (a.groupOrder !== b.groupOrder) return a.groupOrder - b.groupOrder;
    if (a.renderOrder !== b.renderOrder) return a.renderOrder - b.renderOrder;
    const left = camera && faces.get(a.object);
    const right = camera && faces.get(b.object);
    const az = left ? projectedDepth(left) : a.z;
    const bz = right ? projectedDepth(right) : b.z;
    if (az !== bz) return bz - az;
    if (left && right) {
      const order = right.bucket - left.bucket
        || right.source.objectIndex - left.source.objectIndex
        || right.source.faceIndex - left.source.faceIndex;
      if (order) return order;
    } else if (left || right) {
      return left ? -1 : 1;
    }
    return a.id - b.id;
  }

  return {
    compare,
    beginFrame(activeCamera) { camera = activeCamera; frame++; }
  };
}
