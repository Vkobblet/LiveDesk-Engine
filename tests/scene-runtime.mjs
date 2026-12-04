import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const source = await readFile('LiveDeskEngine/Library/SceneImporter.cs', 'utf8');
const runtime = source.match(/private const string RuntimeScript = """\\r?\\n([\\s\\S]*?)\\r?\\n\\s*""";/);
assert.ok(runtime, 'Generated Wallpaper Engine scene runtime is missing');

const script = runtime[1].match(/<script>([\\s\\S]*?)<\\/script>/);
assert.ok(script, 'Scene runtime script element is missing');
new vm.Script(script[1]);

for (const feature of [
  'sceneConfig.particles', 'birdSheet', 'drawLightning', 'drawLeaf',
  'drawBird', 'scene-audio', 'scene-clock', 'cameraParallax',
  'ResizeObserver', 'requestAnimationFrame'
]) assert.ok(script[1].includes(feature), `Scene runtime is missing ${feature}`);

console.log('PASS scene runtime JavaScript syntax and particle, clock, audio and parallax hooks');
