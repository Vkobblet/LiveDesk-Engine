import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const source = await readFile('LiveDeskEngine/Library/SceneImporter.cs', 'utf8');
const runtime = source.match(/private const string RuntimeScript = """\r?\n([\s\S]*?)\r?\n\s*""";/);
assert.ok(runtime, 'Generated Wallpaper Engine scene runtime is missing');

const script = runtime[1].match(/<script>([\s\S]*?)<\/script>/);
assert.ok(script, 'Scene runtime script element is missing');
new vm.Script(script[1]);

for (const feature of [
  'sceneConfig.particles', 'birdSheet', 'drawLightning', 'drawLeaf',
  'drawBird', 'scene-audio', 'scene-clock', 'cameraParallax',
  'ResizeObserver', 'requestAnimationFrame'
]) assert.ok(script[1].includes(feature), 'Scene runtime is missing ' + feature);

for (const [volume, expected] of [[0, 0], [0.7, 0.7], [-1, 0], [2, 1], [undefined, 0.18]]) {
  let volumeAtPlay;
  const audio = { volume: 1, play() { volumeAtPlay = this.volume; return Promise.resolve(); } };
  const canvas = { clientWidth: 100, clientHeight: 100, getContext: () => ({}) };
  const context = vm.createContext({
    sceneConfig: { width: 100, height: 100, particles: [], birdTexture: null, cameraParallax: false },
    document: {
      getElementById: id => id === 'scene-fx' ? canvas : null,
      querySelectorAll: () => [audio]
    },
    window: volume === undefined ? { addEventListener() {} } : { liveDesk: { volume }, addEventListener() {} },
    ResizeObserver: class { observe() {} }, Image: class {}, performance: { now: () => 0 },
    requestAnimationFrame() {}, devicePixelRatio: 1, Math
  });
  new vm.Script(script[1]).runInContext(context);
  assert.equal(volumeAtPlay, expected, 'Scene audio must use the configured volume before playback');
}

let resumed;
let plays = 0;
const pausedAudio = { volume: 1, play() { plays++; return Promise.resolve(); } };
const pausedCanvas = { clientWidth: 100, clientHeight: 100, getContext: () => ({}) };
const pausedWindow = { liveDesk: { volume: 0, paused: true }, addEventListener(_event, callback) { resumed = callback; } };
const pausedContext = vm.createContext({
  sceneConfig: { width: 100, height: 100, particles: [], birdTexture: null, cameraParallax: false },
  document: { getElementById: id => id === 'scene-fx' ? pausedCanvas : null, querySelectorAll: () => [pausedAudio] },
  window: pausedWindow, ResizeObserver: class { observe() {} }, Image: class {}, performance: { now: () => 0 },
  requestAnimationFrame() {}, devicePixelRatio: 1, Math
});
new vm.Script(script[1]).runInContext(pausedContext);
assert.equal(plays, 0, 'Scene audio must not start while initially paused');
pausedWindow.liveDesk.paused = false;
resumed();
resumed();
assert.equal(plays, 1, 'Initially paused scene audio starts once after resuming');

console.log('PASS scene runtime syntax, feature hooks and initial audio volume');
