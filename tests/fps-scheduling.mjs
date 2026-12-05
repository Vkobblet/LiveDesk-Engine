import { strict as assert } from 'node:assert';
import { readFileSync } from 'node:fs';
import { createContext, Script } from 'node:vm';

for (const name of ['orbital', 'rain', 'spectrum', 'prism', 'editor']) {
  const source = readFileSync(new URL(`../LiveDeskEngine/Wallpapers/${name}/scene.js`, import.meta.url), 'utf8');
  const match = source.match(/function frame\(stamp\) \{[\s\S]*?\n\}/);
  assert.ok(match, `${name}: frame function is missing`);

  function simulate(refresh, limit, nextLimit = null, suspendFrames = false) {
    let rendered = 0;
    const state = { fps: limit, paused: false, speed: 1, quality: 1, x: .5, y: .5, audio: 0 };
    const style = { set opacity(_value) { rendered++; } };
    const layer = { config: { kind: 'Text', x: .5, y: .5, motion: 0, parallax: 0, scale: 1,
      audio: 0, opacity: 1, glow: 0, color: '#fff', text: '' }, node: { style }, content: { style: {}, textContent: '' } };
    const context = createContext({
      window: { liveDesk: state }, requestAnimationFrame() {}, devicePixelRatio: 1,
      innerWidth: 100, innerHeight: 100, canvas: { width: 0, height: 0 }, scene: 'orbital',
      orbital() { rendered++; }, rain() {}, spectrum() {}, layers: [layer], Math, Date,
    });
    new Script('let last = 0, time = 0, nextFrame = 0, frameLimit = null, gl = null, uniform = null;\n' + match[0]).runInContext(context);
    for (let frame = 0; frame < refresh * 10; frame++) {
      if (frame === refresh * 5 && nextLimit !== null) state.fps = nextLimit;
      if (suspendFrames && frame >= refresh * 4 && frame < refresh * 6) continue;
      context.frame(frame * 1000 / refresh);
    }
    return rendered;
  }

  for (const [refresh, limit, expected] of [[144, 120, 1200], [60, 15, 150], [60, 30, 300], [60, 60, 600], [60, 144, 600],
    [144, 0, 1440],
    [144, 144, 1440], [165, 165, 1650], [240, 240, 2400]]) {
    const actual = simulate(refresh, limit);
    assert.ok(Math.abs(actual - expected) <= 1,
      `${name}: ${limit} FPS at ${refresh} Hz produced ${actual} frames over 10 simulated seconds`);
  }
  assert.ok(Math.abs(simulate(60, 30, 60) - 450) <= 1, `${name}: changing the FPS limit did not take effect`);
  assert.ok(Math.abs(simulate(60, 60, null, true) - 480) <= 1, `${name}: frame scheduling did not recover after suspension`);
  console.log(`PASS ${name} frame scheduling at simulated display refresh rates`);
}
