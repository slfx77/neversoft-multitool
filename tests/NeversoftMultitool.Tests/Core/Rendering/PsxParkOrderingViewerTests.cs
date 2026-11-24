namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class PsxParkOrderingViewerTests
{
    [Theory]
    [InlineData("buckets")]
    [InlineData("movement")]
    [InlineData("stock")]
    public Task RenderListUsesSourceCornersAndKeepsStockPriorities(string group) =>
        ViewerNodeHarness.RunAsync(Harness, "psx-park-ordering.js", group);

    private const string Harness = """
        import assert from 'node:assert/strict';
        import fs from 'node:fs';
        const load = path => import('data:text/javascript;base64,' + fs.readFileSync(path).toString('base64'));
        const { createPsxParkOrdering } = await load(process.argv[2]);
        const THREE = await load(process.argv[3]);
        const group = process.argv[4];
        let checks = 0;
        function check(actual, expected) { assert.deepEqual(actual, expected); checks++; }

        const root = new THREE.Group();
        const camera = new THREE.PerspectiveCamera(60, 1, .1, 30000);
        function mesh(points, objectIndex, faceIndex, bias = 0, grouped = false) {
          const surface = new THREE.Mesh();
          const node = grouped ? new THREE.Group().add(surface) : surface;
          if (points) node.userData.neversoftPsxOrderingFace = { corners: points, objectIndex, faceIndex, bias };
          root.add(node);
          return { object: surface, id: surface.id, z: 0, groupOrder: 0, renderOrder: 0 };
        }
        function triangle(x, z) { return [x, 0, z, x + 1, 0, z, x, 1, z]; }
        const quarterPipe = mesh([...triangle(-5, -20), -5, 1, -80], 1, 1, 0, true);
        const wall = mesh(triangle(-60, -35), 2, 5);
        const a = mesh(triangle(0, -20.1), 2, 0);
        const b = mesh(triangle(0, -21.0), 1, 1);
        const c = mesh(triangle(0, -20.1), 2, 3);
        const positive = mesh(triangle(0, -19), 1, 2, 12);
        const negative = mesh(triangle(0, -27), 1, 3, -24);
        const clipped0 = mesh(triangle(0, -8), 4, 6, -200);
        const clipped1 = mesh(triangle(0, -20), 6, 1, -800);
        const clippedFar0 = mesh(triangle(0, -9000), 0, 2);
        const clippedFar1 = mesh(triangle(0, -11000), 0, 1);
        const wideDepth = mesh(triangle(0, -40000 / 2.25), 1, 0, -24000);
        const upperEqual = mesh(triangle(0, -(2191 * 4 + 2) / 2.25), 3, 1);
        const upperNear = mesh(triangle(0, -(2190 * 4 + 2) / 2.25), 3, 1);
        const behind = mesh(triangle(0, 40000 / 2.25), 1, 0, 40000);
        const lowerEqual = mesh(triangle(0, -(1808 * 4 + 2) / 2.25), 3, 1);
        const lowerNear = mesh(triangle(0, -(1807 * 4 + 2) / 2.25), 3, 1);
        const invalid = mesh([0, 0], 0, 0);
        const stock = [mesh(), mesh(), mesh()];
        const ordering = createPsxParkOrdering(root, true);
        function frame(view = camera) {
          root.updateMatrixWorld(true);
          view.updateMatrixWorld(true);
          ordering.beginFrame(view);
        }
        function sorted(items) { return [...items].sort(ordering.compare); }
        function expectOrder(input, output) {
          check(sorted(input).map(item => item.id), output.map(item => item.id));
        }
        frame();

        if (group === 'buckets') {
          check(createPsxParkOrdering(root, false), null);
          check(createPsxParkOrdering(root), null);
          check(createPsxParkOrdering(new THREE.Group().add(invalid.object.clone()), true), null);
          expectOrder([wall, quarterPipe], [quarterPipe, wall]); // The fourth corner is farthest.
          expectOrder([a, b, c], [c, a, b]); // Both source ordinals sort in reverse in one bucket.
          expectOrder([a, negative, positive], [positive, a, negative]); // Bias is in OT units.
          expectOrder([clipped0, clipped1], [clipped1, clipped0]);
          expectOrder([clippedFar1, clippedFar0], [clippedFar0, clippedFar1]);
          // (32767 - 24000) >> 2 = 2191. Without IR3 saturation this would be 4000.
          expectOrder([wideDepth, upperNear, upperEqual], [upperEqual, wideDepth, upperNear]);
          // (-32768 + 40000) >> 2 = 1808. Behind-camera arithmetic is tested in isolation.
          expectOrder([behind, lowerNear, lowerEqual], [lowerEqual, behind, lowerNear]);
        } else if (group === 'movement') {
          camera.position.z = .5;
          frame();
          expectOrder([a, b], [b, a]); // Translation put b into the next bucket.
          camera.position.z = 0;
          camera.lookAt(-1, 0, 0);
          frame();
          expectOrder([quarterPipe, wall], [wall, quarterPipe]);
          camera.lookAt(0, 0, -1);
          quarterPipe.object.parent.position.z = 65;
          frame();
          expectOrder([quarterPipe, wall], [wall, quarterPipe]); // Cached corner depths follow the tagged parent.
          quarterPipe.object.parent.position.z = 0;
        } else if (group === 'stock') {
          for (const view of [camera, new THREE.OrthographicCamera(-5, 5, 5, -5, .1, 30000)]) {
            frame(view);
            function ndc(depth) { return new THREE.Vector3(0, 0, -depth).applyMatrix4(view.projectionMatrix).z; }
            stock[0].z = ndc(20.7);
            stock[1].z = ndc(20.4);
            stock[2].z = stock[0].z;
            invalid.z = ndc(21.25);
            expectOrder([stock[1], stock[2], invalid, stock[0]], [invalid, stock[0], stock[2], stock[1]]);
            const items = [a, stock[1], c, stock[2], b, stock[0]];
            const expected = [stock[0], stock[2], c, a, b, stock[1]];
            for (let i = 0; i < items.length; i++) {
              expectOrder([...items.slice(i), ...items.slice(0, i)], expected);
            }
            // Matrix multiplication in Three may use a reciprocal first; use our
            // explicit projection for the exact floating-point mixed-class tie.
            const d = (11 * 4 + 2) / 2.25;
            const p = view.projectionMatrix.elements;
            stock[0].z = (p[14] - p[10] * d) / (p[15] - p[11] * d);
            expectOrder([stock[0], b, a], [a, b, stock[0]]);
            stock[0].renderOrder = 1;
            c.groupOrder = 2;
            expectOrder([c, stock[0], a], [a, stock[0], c]);
            c.groupOrder = 0;
            stock[0].renderOrder = 0;
          }
        } else throw Error('Unexpected group ' + group);
        console.log(JSON.stringify({group, checks}));
        """;
}
