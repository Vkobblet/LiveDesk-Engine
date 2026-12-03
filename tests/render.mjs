import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const { chromium } = require(process.env.LIVEDESK_PLAYWRIGHT || 'playwright');
const base = fileURLToPath(new URL('../LiveDeskEngine/Wallpapers/', import.meta.url));
const browser = await chromium.launch({
  executablePath: process.env.CHROMIUM || undefined,
  args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader']
});
try {
  for (const name of ['orbital', 'rain', 'spectrum', 'prism', 'editor']) {
    const page = await browser.newPage({ viewport: { width: 640, height: 360 } });
    const errors = [];
    page.on('pageerror', error => errors.push(String(error)));
    page.on('console', message => {
      if (message.type() === 'error') errors.push(message.text());
    });
    await page.addInitScript(() => {
      const incoming = new EventTarget();
      window.chrome = { ...window.chrome, webview: incoming };
      window.liveDesk = { paused: false, fps: 30, quality: 1, speed: 1, x: .5, y: .5, audio: 0 };
    });
    await page.route('https://wall.local/**', async route => {
      const file = new URL(route.request().url()).pathname.slice(1);
      const formats = { '.html': 'text/html', '.js': 'text/javascript', '.frag': 'text/plain' };
      if (name === 'editor' && file === 'project.js') {
        await route.fulfill({ contentType: 'text/javascript', body: 'window.sceneProject={background:"#0e1024",layers:[]};' });
      } else if (name === 'editor' && file === 'water.frag') {
        await route.fulfill({ contentType: 'text/plain', body: 'precision mediump float;uniform vec2 u_resolution;void main(){gl_FragColor=vec4(gl_FragCoord.xy/u_resolution,0.7,1.0);}' });
      } else {
        assert.match(file, /^(index\.html|scene\.js)$/);
        await route.fulfill({ body: await readFile(path.join(base, name, file)), contentType: formats[path.extname(file)] });
      }
    });
    await page.goto('https://wall.local/index.html');
    if (name === 'editor') {
      await page.evaluate(() => {
        const layer = { kind: 'GLSL', asset: 'water.frag', x: .5, y: .5, scale: 1, opacity: 1, motion: .5, parallax: .4, audio: .4, glow: 0, color: '#ab8cff' };
        const project = { background: '#0f1629', layers: [layer, { ...layer, kind: 'Text', text: 'LiveDesk test' }] };
        window.chrome.webview.dispatchEvent(new MessageEvent('message', { data: { project } }));
      });
      await page.getByText('LiveDesk test', { exact: true }).waitFor();
      await page.waitForFunction(() => document.querySelector('canvas')?.width === 640);
    } else {
      await page.waitForFunction(() => document.querySelector('canvas').width === 640);
    }
    await page.waitForTimeout(180);
    let before = await page.screenshot({ type: 'jpeg', quality: 87 });
    assert.ok(before.length > 4000, `${name} produced a blank or tiny frame`);
    if (name !== 'editor') {
      await page.evaluate(() => Object.assign(window.liveDesk, { x: .92, y: .15, audio: .8, speed: 1.75 }));
      await page.waitForTimeout(240);
      const after = await page.screenshot({ type: 'jpeg', quality: 87 });
      assert.ok(!before.equals(after), `${name} did not render a changed frame`);
      if (process.env.LIVEDESK_RECORD_POSTERS === '1')
        await writeFile(path.join(base, name, 'poster.jpg'), before);
    }
    assert.deepEqual(errors, [], name);
    console.log(`PASS ${name} · ${before.length} bytes`);
    await page.close();
  }
} finally {
  await browser.close();
}
