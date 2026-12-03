import { readFileSync } from 'node:fs';
import { strict as assert } from 'node:assert';
import { Script, createContext } from 'node:vm';

const source = readFileSync(new URL('../LiveDeskEngine/Engine/Surface.cs', import.meta.url), 'utf8');
const bridge = source.match(/string Bridge = """([\s\S]*?)""";/)[1];
const player = source.match(/string Player = """([\s\S]*?)""";/)[1];
new Script(player.match(/<script>([\s\S]*?)<\/script>/)[1]);
const callbacks = new Map();
let nativeId = 0;
let message;
let paints = 0;
const media = { paused: false, pause() { this.paused = true; }, play() { this.paused = false; return Promise.resolve(); } };
const animation = { playState:'running', pause() { this.playState = 'paused'; }, play() { this.playState = 'running'; } };
const window = {
    requestAnimationFrame(callback) { callbacks.set(++nativeId, callback); return nativeId; },
    cancelAnimationFrame(id) { callbacks.delete(id); },
    chrome: { webview: { addEventListener(_type, callback) { message = callback; } } },
    dispatchEvent() {},
};
window.top = window;
new Script(bridge).runInContext(createContext({
    window,
    CustomEvent: class {},
    document: {
        addEventListener() {},
        documentElement: { style: {} },
        getAnimations: () => [animation],
        querySelectorAll: () => [media],
    },
}));
const state = paused => message({data:{paused, volume:0, speed:1, brightness:1, contrast:1, saturation:1}});
for (let cycle = 0; cycle < 100; cycle++) {
    window.requestAnimationFrame(() => paints++);
    state(true);
    assert.equal(callbacks.size, 0);
    assert.equal(media.paused, true);
    assert.equal(animation.playState, 'paused');
    window.cancelAnimationFrame(window.requestAnimationFrame(() => assert.fail('Cancelled callback ran')));
    state(false);
    assert.equal(callbacks.size, 1);
    assert.equal(media.paused, false);
    assert.equal(animation.playState, 'running');
    const [[id, callback]] = callbacks;
    callbacks.delete(id);
    callback(cycle);
    assert.equal(paints, cycle + 1);
}
console.log('PASS 100 browser bridge pause/reveal cycles preserve media and pending animation callbacks');
