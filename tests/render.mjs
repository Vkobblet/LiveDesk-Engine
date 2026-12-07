import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { createHash } from 'node:crypto';
import { createRequire } from 'node:module';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { promisify } from 'node:util';

const args = process.argv.slice(2);
const objBasicOnly = args.length === 1 && args[0] === '--obj-basic';
const freshAfterWorkshop = args.length === 1 && args[0] === '--fresh-after-workshop';
const restartAfterWorkshop = freshAfterWorkshop || process.env.LIVEDESK_RESTART_CHROMIUM_AFTER_WORKSHOP === '1';
const boundaryMode = args.length === 1 && args[0].startsWith('--obj-boundary=')
  ? args[0].slice('--obj-boundary='.length) : null;
assert.ok(args.length === 0 || objBasicOnly || freshAfterWorkshop || ['reuse', 'restart'].includes(boundaryMode),
  'Usage: node tests/render.mjs [--obj-basic | --obj-boundary=reuse | --obj-boundary=restart | --fresh-after-workshop]');

const require = createRequire(import.meta.url);
const { chromium } = require(process.env.LIVEDESK_PLAYWRIGHT || 'playwright');
const root = fileURLToPath(new URL('../', import.meta.url));
const base = path.join(root, 'LiveDeskEngine', 'Wallpapers');
const fixtures = process.env.LIVEDESK_VISUAL_FIXTURES || path.join(root, 'TestResults', 'visual-fixtures');
const reportDirectory = boundaryMode ? 'visual-obj-boundary-' + boundaryMode
  : objBasicOnly ? 'visual-obj-basic' : freshAfterWorkshop ? 'visual-fresh-after-workshop' : 'visual';
const output = process.env.LIVEDESK_VISUAL_OUTPUT || path.join(root, 'TestResults', reportDirectory);
const viewports = [
  { width: 640, height: 360 },
  { width: 800, height: 600 },
  { width: 1280, height: 720 },
  { width: 1280, height: 540 }
];
await mkdir(output, { recursive: true });

const launchBrowser = () => chromium.launch({
  executablePath: process.env.CHROMIUM || undefined,
  args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--autoplay-policy=no-user-gesture-required']
});
let browser = await launchBrowser();
const report = [];
function note(message) {
  report.push(message);
  console.log(message);
}
const sampleProcesses = promisify(execFile);
async function recordChromiumProcesses(stage) {
  if (process.platform !== 'win32') return;
  try {
    const { stdout } = await sampleProcesses('pwsh', [
      '-NoProfile', '-NonInteractive', '-Command',
      `$processes = @(Get-Process -Name 'chrome','chrome-headless-shell' -ErrorAction SilentlyContinue)
      ConvertTo-Json -Compress -InputObject @($processes | Select-Object Id, CPU, WorkingSet64, PrivateMemorySize64)`
    ], { timeout: 5000, windowsHide: true });
    note('Chromium processes ' + JSON.stringify({ stage, at: new Date().toISOString(), processes: JSON.parse(stdout) }));
  } catch (error) {
    note('Chromium process sample unavailable (' + stage + '): ' + error.message);
  }
}
function pass(message) {
  report.push('PASS ' + message);
  console.log('PASS ' + message);
}
function fail(message) {
  report.push('FAIL ' + message);
  throw new Error(message);
}
async function captureFrame(page) {
  // Playwright's screenshot waits for document.fonts.ready. A wallpaper may
  // intentionally keep a remote font pending forever, so capture the rendered
  // compositor surface directly through CDP instead of blocking on font loading.
  const session = await page.context().newCDPSession(page);
  try {
    const result = await session.send('Page.captureScreenshot', {
      format: 'png',
      fromSurface: true,
      captureBeyondViewport: false
    });
    return Buffer.from(result.data, 'base64');
  } finally {
    await session.detach();
  }
}
async function save(page, name) {
  await writeFile(path.join(output, name + '.png'), await captureFrame(page));
}
async function collectErrors(page, errors) {
  page.on('pageerror', error => errors.push(String(error)));
  page.on('console', message => {
    if (message.type() === 'error') errors.push(message.text());
  });
}

async function renderModels(names) {
  // Render the exact self-contained documents emitted by OBJ/glTF/GLB importers.
  for (const name of names) {
    const file = path.join(fixtures, name + '.html');
    const fixture = await readFile(file);
    const sha256 = createHash('sha256').update(fixture).digest('hex');
    if (objBasicOnly || boundaryMode || freshAfterWorkshop)
      note(`${name}: Chromium ${browser.version()}, fixture SHA-256 ${sha256}`);
    for (const viewport of [viewports[0], viewports[1], viewports[3]]) {
      const page = await browser.newPage({ viewport });
      const errors = [];
      const failures = [];
      await collectErrors(page, errors);
      page.on('requestfailed', request => failures.push({ url: request.url(), error: request.failure()?.errorText }));
      page.on('crash', () => failures.push({ error: 'Page renderer crashed' }));
      await page.addInitScript(() => {
        window.__liveDeskGlErrors = [];
        const proto = WebGL2RenderingContext.prototype;
        window.__liveDeskTextureCreations = 0;
        window.__liveDeskImageUploads = 0;
        const createTexture = proto.createTexture;
        proto.createTexture = function(...args) { window.__liveDeskTextureCreations++; return createTexture.apply(this, args); };
        const originalGetError = proto.getError;
        for (const method of ['texImage2D', 'generateMipmap', 'texParameteri', 'pixelStorei', 'drawArrays',
          'vertexAttribPointer', 'uniformMatrix4fv', 'uniform1f', 'uniform1i', 'readPixels']) {
          const original = proto[method];
          proto[method] = function(...args) {
            if (method === 'texImage2D' && args.at(-1) instanceof HTMLImageElement) window.__liveDeskImageUploads++;
            const result = original.apply(this, args);
            const error = originalGetError.call(this);
            if (error !== this.NO_ERROR) window.__liveDeskGlErrors.push({ method, error });
            return result;
          };
        }
        const original = HTMLCanvasElement.prototype.getContext;
        HTMLCanvasElement.prototype.getContext = function(type, options) {
          if (type === 'webgl2') options = { ...options, preserveDrawingBuffer: true };
          return original.call(this, type, options);
        };
      });
      const started = performance.now();
      let response;
      let navigationMs;
      try {
        response = await page.goto(pathToFileURL(file).href);
        navigationMs = Math.round(performance.now() - started);
        // The importer writes the canvas into the HTML, so it is present after navigation.
        const size = await page.locator('#view').evaluate(canvas => ({
          width: canvas.width,
          height: canvas.height
        }), undefined, { timeout: 15000 });
        assert.ok(size.width > 0 && size.height > 0, 'Model canvas has no drawable area: ' + JSON.stringify(size));
      } catch (error) {
        let timer;
        let documentState;
        try {
          documentState = await Promise.race([
            page.evaluate(() => {
              const canvas = document.querySelector('#view');
              return { readyState: document.readyState, width: canvas?.width, height: canvas?.height,
                rendererError: document.querySelector('#error')?.textContent?.slice(0, 500) };
            }),
            new Promise(resolve => { timer = setTimeout(() => resolve({ error: 'Page evaluation timed out' }), 3000); })
          ]);
        } catch (diagnosticError) {
          documentState = { error: String(diagnosticError) };
        } finally {
          clearTimeout(timer);
        }
        const diagnostics = JSON.stringify({ name, viewport, file, sha256, browserVersion: browser.version(),
          url: page.url(), responseStatus: response?.status(), navigationMs, elapsedMs: Math.round(performance.now() - started),
          documentState, failures, errors });
        report.push('Model load diagnostics: ' + diagnostics);
        throw new Error('Model load diagnostics: ' + diagnostics, { cause: error });
      }
      await page.waitForTimeout(900);
      const pixels = await page.evaluate(() => {
        const canvas = document.querySelector('#view');
        const gl = canvas.getContext('webgl2');
        if (!gl) return { webgl: false, count: 0, error: 'WebGL 2 unavailable' };
        const rendererErrors = [];
        let pending;
        while ((pending = gl.getError()) !== gl.NO_ERROR && rendererErrors.length < 16) rendererErrors.push(pending);
        const data = new Uint8Array(canvas.width * canvas.height * 4);
        gl.readPixels(0, 0, canvas.width, canvas.height, gl.RGBA, gl.UNSIGNED_BYTE, data);
        const readError = gl.getError();
        let count = 0;
        for (let i = 0; i < data.length; i += 4) {
          if (Math.abs(data[i] - 9) + Math.abs(data[i + 1] - 14) + Math.abs(data[i + 2] - 24) > 24) count++;
        }
        return { webgl: true, count, width: canvas.width, height: canvas.height, rendererErrors, readError,
          methodErrors: window.__liveDeskGlErrors, hint: document.querySelector('#hint')?.textContent || '' };
      });
      assert.equal(pixels.webgl, true, name + ' failed to create WebGL 2');
      assert.ok(pixels.count > 20, name + ' rendered no visible geometry: ' + JSON.stringify(pixels));
      assert.deepEqual(pixels.rendererErrors, [], name + ' renderer WebGL errors: ' + JSON.stringify(pixels));
      assert.deepEqual(pixels.methodErrors, [], name + ' WebGL operation errors: ' + JSON.stringify(pixels));
      assert.equal(pixels.readError, 0, name + ' readPixels WebGL error');
      assert.ok(!pixels.hint.includes('Не удалось декодировать'), name + ' texture decode failed');
      if (name === 'obj-shared-texture') {
        const textureCounts = await page.evaluate(() => [window.__liveDeskTextureCreations, window.__liveDeskImageUploads]);
        assert.deepEqual(textureCounts, [2, 1], 'OBJ groups should share one image upload and one untextured fallback');
      }
      assert.equal(await page.locator('#error').count(), 0, name + ' displayed a renderer error');
      await page.waitForTimeout(900);
      if (viewport === viewports[0]) {
        const first = await captureFrame(page);
        await page.waitForTimeout(900);
        const second = await captureFrame(page);
        assert.ok(!first.equals(second), name + ' animation/camera frame remained frozen');
        await save(page, name + '-' + viewport.width + 'x' + viewport.height);
        // Keep the 3D renderer alive for a longer interval and confirm the scene still has visible pixels.
        await page.waitForTimeout(10000);
        const finalState = await page.evaluate(() => {
          const canvas = document.querySelector('#view');
          const gl = canvas.getContext('webgl2');
          const rendererErrors = [];
          let pending;
          while ((pending = gl.getError()) !== gl.NO_ERROR && rendererErrors.length < 16) rendererErrors.push(pending);
          gl.finish();
          const data = new Uint8Array(canvas.width * canvas.height * 4);
          gl.readPixels(0, 0, canvas.width, canvas.height, gl.RGBA, gl.UNSIGNED_BYTE, data);
          const readError = gl.getError();
          let visible = 0;
          for (let i = 0; i < data.length; i += 4) {
            if (Math.abs(data[i] - 9) + Math.abs(data[i + 1] - 14) + Math.abs(data[i + 2] - 24) > 24) visible++;
          }
          return { contextLost: gl.isContextLost(), width: canvas.width, height: canvas.height, visible, rendererErrors, readError,
            methodErrors: window.__liveDeskGlErrors, hint: document.querySelector('#hint')?.textContent || '' };
        });
        assert.equal(finalState.contextLost, false, name + ' lost its WebGL context during the 10-second playback soak');
        assert.deepEqual(finalState.rendererErrors, [], name + ' renderer produced WebGL errors during the 10-second playback soak: ' + JSON.stringify(finalState));
        assert.deepEqual(finalState.methodErrors, [], name + ' WebGL operation errors during the 10-second playback soak: ' + JSON.stringify(finalState));
        assert.equal(finalState.readError, 0, name + ' pixel readback failed during the 10-second playback soak: ' + JSON.stringify(finalState));
        assert.ok(finalState.width > 0 && finalState.height > 0 && finalState.visible > 20,
          name + ' geometry disappeared or rendering stopped during the 10-second playback soak: ' + JSON.stringify(finalState));
        await save(page, name + '-soak-' + viewport.width + 'x' + viewport.height);
      }
      assert.deepEqual(errors, [], name + ' browser errors');
      pass(name + ' WebGL 2 rendered ' + pixels.count + ' non-background pixels at ' + viewport.width + 'x' + viewport.height);
      await page.close();
    }
  }
}

async function renderSuite() {
  // Existing interactive scenes: real browser layout, canvas rendering and changing frames.
  for (const name of ['orbital', 'rain', 'spectrum', 'prism', 'editor']) {
    for (const viewport of (name === 'editor' ? [viewports[0]] : viewports)) {
      const page = await browser.newPage({ viewport });
      const errors = [];
      await collectErrors(page, errors);
      await page.addInitScript(() => {
        const incoming = new EventTarget();
        window.chrome = { ...window.chrome, webview: incoming };
        window.liveDesk = { paused: false, fps: 30, quality: 1, speed: 1, x: .5, y: .5, audio: 0 };
        const original = HTMLCanvasElement.prototype.getContext;
        HTMLCanvasElement.prototype.getContext = function(type, options) {
          if (type === 'webgl' || type === 'webgl2' || type === 'experimental-webgl')
            options = { ...options, preserveDrawingBuffer: true };
          return original.call(this, type, options);
        };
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
      }
      await page.waitForFunction(() => {
        const canvas = document.querySelector('canvas');
        return canvas && canvas.width > 0 && canvas.height > 0;
      });
      await page.waitForTimeout(500);
      const capture = viewport === viewports[0];
      let before = null;
      if (capture) {
        before = await captureFrame(page);
        assert.ok(before.length > 1500, name + ' rendered a blank or tiny frame');
      }
      if (name !== 'editor') {
        await page.evaluate(() => Object.assign(window.liveDesk, { x: .92, y: .15, audio: .8, speed: 1.75 }));
        await page.waitForTimeout(650);
        if (capture) {
          const after = await captureFrame(page);
          assert.ok(!before.equals(after), name + ' did not produce changing frames');
        }
      }
      assert.deepEqual(errors, [], name + ' browser errors');
      if (capture) await save(page, name + '-' + viewport.width + 'x' + viewport.height);
      pass(name + ' rendered at ' + viewport.width + 'x' + viewport.height);
      await page.close();
    }
  }

  // Unity WebGL project archive: project.json entry, Build/*.data and real WebAssembly startup.
  {
    const unityRoot = path.join(fixtures, 'unity-webgl');
    const page = await browser.newPage({ viewport: viewports[0] });
    const errors = [];
    await collectErrors(page, errors);
    await page.addInitScript(() => {
      const original = HTMLCanvasElement.prototype.getContext;
      HTMLCanvasElement.prototype.getContext = function(type, options) {
        if (type === 'webgl2') options = { ...options, preserveDrawingBuffer: true };
        return original.call(this, type, options);
      };
    });
    await page.route('https://unity.local/**', async route => {
      const url = new URL(route.request().url());
      const relative = decodeURIComponent(url.pathname.slice(1));
      const file = path.join(unityRoot, relative);
      const extension = path.extname(file).toLowerCase();
      const types = {
        '.html': 'text/html; charset=utf-8',
        '.js': 'text/javascript; charset=utf-8',
        '.data': 'application/octet-stream',
        '.wasm': 'application/wasm',
        '.gif': 'image/gif'
      };
      try {
        await route.fulfill({ body: await readFile(file), contentType: types[extension] || 'application/octet-stream' });
      } catch {
        await route.fulfill({ status: 404, body: 'Missing Unity WebGL resource: ' + relative });
      }
    });
    await page.goto('https://unity.local/index.html');
    await page.waitForFunction(() => window.__unityResult?.answer === 42, null, { timeout: 15000 });
    const result = await page.evaluate(() => {
      const canvas = document.querySelector('#unity-canvas');
      const gl = canvas.getContext('webgl2');
      gl.finish();
      const pixel = new Uint8Array(4);
      gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
      return {
        answer: window.__unityResult.answer,
        dataBytes: window.__unityResult.dataBytes,
        frameCount: Number(canvas.dataset.frames || 0),
        canvasWidth: canvas.width,
        canvasHeight: canvas.height,
        pixel: Array.from(pixel),
        glError: gl.getError(),
        policy: document.querySelector('meta[http-equiv="Content-Security-Policy"]')?.content || ''
      };
    });
    assert.equal(result.answer, 42, 'Unity WebAssembly export did not execute');
    assert.ok(result.dataBytes > 0, 'Unity .data payload was not loaded');
    assert.ok(result.canvasWidth > 0 && result.canvasHeight > 0 && result.frameCount >= 1,
      'Unity WebGL canvas did not start rendering: ' + JSON.stringify(result));
    assert.ok(result.pixel[2] > 80, 'Unity WebGL canvas rendered a black frame: ' + JSON.stringify(result));
    assert.equal(result.glError, 0, 'Unity WebGL renderer returned an error');
    assert.match(result.policy, /wasm-unsafe-eval/, 'Wallpaper CSP does not allow WebAssembly compilation');
    const beforeFrames = result.frameCount;
    await page.waitForFunction(previous => Number(document.querySelector('#unity-canvas')?.dataset.frames || 0) > previous,
      beforeFrames, { timeout: 5000 });
    const afterFrames = await page.locator('#unity-canvas').getAttribute('data-frames');
    assert.ok(Number(afterFrames) > beforeFrames, 'Unity WebGL animation did not advance');
    assert.deepEqual(errors, [], 'Unity WebGL browser errors');
    await save(page, 'unity-webgl-' + viewports[0].width + 'x' + viewports[0].height);
    pass('Unity WebGL project loaded .data and WebAssembly, and rendered animated WebGL frames');
    await page.close();
  }

  // Bundled real media files: decoding, animation/playback and visible non-empty output.
  const diagnostic = path.join(base, 'diagnostic');
  for (const viewport of [viewports[0], viewports[1], viewports[3]]) {
    for (const kind of ['png', 'gif', 'mp4']) {
      const file = path.join(diagnostic, kind, kind === 'mp4' ? 'pattern.mp4' : 'pattern.' + kind);
      const page = await browser.newPage({ viewport });
      const errors = [];
      await collectErrors(page, errors);
      await page.goto(pathToFileURL(file).href, { waitUntil: 'domcontentloaded' });
      if (kind === 'mp4') {
        await page.waitForFunction(() => {
          const video = document.querySelector('video');
          return video && video.readyState >= 2;
        }, null, { timeout: 15000 });
        const started = await page.evaluate(async () => {
          const video = document.querySelector('video');
          try { await video.play(); return { time: video.currentTime, paused: video.paused }; }
          catch (error) { return { error: String(error) }; }
        });
        assert.equal(started.paused, false, 'MP4 playback did not start: ' + JSON.stringify(started));
        await page.waitForTimeout(900);
        const advanced = await page.evaluate(() => document.querySelector('video').currentTime);
        assert.ok(advanced > started.time + .2 || advanced < started.time,
          'MP4 playback clock did not advance');
      } else {
        await page.waitForFunction(() => document.images[0]?.complete && document.images[0].naturalWidth > 0);
        if (kind === 'gif' && viewport === viewports[0]) {
          const before = await captureFrame(page);
          await page.waitForTimeout(1200);
          const after = await captureFrame(page);
          assert.ok(!before.equals(after), 'GIF frame did not animate');
        } else if (kind === 'png') {
          const pixel = await page.evaluate(() => {
            const image = document.images[0];
            const canvas = document.createElement('canvas');
            canvas.width = image.naturalWidth; canvas.height = image.naturalHeight;
            const context = canvas.getContext('2d');
            context.drawImage(image, 0, 0);
            return Array.from(context.getImageData(0, 0, canvas.width, canvas.height).data.slice(0, 4));
          });
          assert.ok(pixel[0] + pixel[1] + pixel[2] > 80 && pixel[3] > 0, 'PNG decoded to a blank/transparent pixel');
        }
      }
      if (viewport === viewports[0]) {
        const shot = await captureFrame(page);
        assert.ok(shot.length > 500, kind + ' screenshot is empty');
        await save(page, 'diagnostic-' + kind + '-' + viewport.width + 'x' + viewport.height);
      }
      assert.deepEqual(errors, [], kind + ' media errors');
      pass(kind.toUpperCase() + ' decoded and displayed at ' + viewport.width + 'x' + viewport.height);
      await page.close();
    }

    // HTML test wallpaper: verify all three expected animation colors over time.
    const htmlPage = await browser.newPage({ viewport });
    const htmlErrors = [];
    await collectErrors(htmlPage, htmlErrors);
    await htmlPage.goto(pathToFileURL(path.join(diagnostic, 'html', 'index.html')).href);
    const colors = [];
    for (let frame = 0; frame < 4; frame++) {
      await htmlPage.waitForTimeout(550);
      colors.push(await htmlPage.evaluate(() => getComputedStyle(document.documentElement).backgroundColor));
    }
    assert.ok(new Set(colors).size >= 3, 'HTML wallpaper did not cycle through expected background colors: ' + colors.join(','));
    assert.deepEqual(htmlErrors, [], 'HTML wallpaper browser errors');
    if (viewport === viewports[0]) await save(htmlPage, 'diagnostic-html-' + viewport.width + 'x' + viewport.height);
    pass('HTML wallpaper animated through expected colors at ' + viewport.width + 'x' + viewport.height);
    await htmlPage.close();
  }

  // Render real scene.pkg, loose scene.json and nested ZIP outputs, including particle systems.
  for (const name of ['scene-pkg', 'scene-zip', 'scene-json', 'scene-workshop']) {
    const file = path.join(fixtures, name, 'index.html');
    assert.ok(await readFile(file).then(() => true).catch(() => false), 'Missing generated scene fixture: ' + file);
    for (const viewport of [viewports[0], viewports[3]]) {
      const page = await browser.newPage({ viewport });
      const errors = [];
      const failures = [];
      page.on('requestfailed', request => failures.push({ url: request.url(), error: request.failure()?.errorText }));
      page.on('crash', () => failures.push({ error: 'Page renderer crashed' }));
      page.on('pageerror', error => errors.push(String(error)));
      page.on('console', message => {
        if (message.type() === 'error' && !/audio|decode/i.test(message.text())) errors.push(message.text());
      });
      await page.addInitScript(() => {
        window.__sceneFrameCount = 0;
        window.__scenePaintCalls = 0;
        for (const method of ['fill', 'stroke', 'fillRect', 'strokeRect', 'drawImage', 'fillText', 'strokeText']) {
          const original = CanvasRenderingContext2D.prototype[method];
          CanvasRenderingContext2D.prototype[method] = function(...args) {
            window.__scenePaintCalls++;
            return original.apply(this, args);
          };
        }
        const requestFrame = window.requestAnimationFrame.bind(window);
        window.requestAnimationFrame = callback => requestFrame(timestamp => {
          window.__sceneFrameCount++;
          callback(timestamp);
        });
        HTMLMediaElement.prototype.play = () => Promise.resolve();
      });
      let response;
      try {
        response = await page.goto(pathToFileURL(file).href, { waitUntil: 'domcontentloaded' });
        // DOM readiness does not depend on the compositor scheduling an animation frame.
        await page.waitForFunction(() => document.querySelector('svg') && document.querySelector('#scene-fx'),
          null, { polling: 100 });
      } catch (error) {
        let documentState;
        try {
          documentState = await Promise.race([
            page.evaluate(() => ({ url: location.href, readyState: document.readyState,
              title: document.title, svg: !!document.querySelector('svg'), canvas: !!document.querySelector('#scene-fx'),
              body: document.body?.innerText?.slice(0, 1000) })),
            new Promise(resolve => setTimeout(() => resolve({ error: 'Page evaluation timed out' }), 3000))
          ]);
        } catch (diagnosticError) { documentState = { error: String(diagnosticError) }; }
        const diagnostics = JSON.stringify({ name, viewport, file, responseStatus: response?.status(),
          currentUrl: page.url(), closed: page.isClosed(), documentState, failures, errors });
        report.push('Scene load diagnostics: ' + diagnostics);
        console.error('Scene load diagnostics:', diagnostics);
        throw error;
      }
      await page.waitForTimeout(name === 'scene-workshop' ? 2500 : 500);
      const state = await page.evaluate(async () => {
        const svg = document.querySelector('svg');
        const imageElements = [...svg.querySelectorAll('image')];
        const imageResults = await Promise.all(imageElements.map(async element => {
          const href = element.getAttribute('href') || element.getAttributeNS('http://www.w3.org/1999/xlink', 'href');
          if (!href) return { loaded: false, href: '' };
          const image = new Image();
          image.src = href;
          try {
            await image.decode();
            return { loaded: image.naturalWidth > 0 && image.naturalHeight > 0, width: image.naturalWidth, height: image.naturalHeight };
          } catch {
            return { loaded: false, href };
          }
        }));
        const canvas = document.querySelector('#scene-fx');
        const configScript = [...document.scripts].find(script => script.textContent.includes('const sceneConfig='));
        const configMatch = configScript?.textContent.match(/const sceneConfig=(.*);/s);
        let particleConfig = [];
        try { particleConfig = configMatch ? JSON.parse(configMatch[1]).particles : []; } catch {}
        return {
          viewBox: svg.getAttribute('viewBox'),
          svgWidth: svg.getBoundingClientRect().width,
          svgHeight: svg.getBoundingClientRect().height,
          imageCount: imageElements.length,
          loadedImages: imageResults.filter(item => item.loaded).length,
          imageResults,
          canvasWidth: canvas.width,
          canvasHeight: canvas.height,
          paintCalls: window.__scenePaintCalls,
          particleConfig,
          frameCount: window.__sceneFrameCount
        };
      });
      assert.ok(state.viewBox && state.svgWidth > 0 && state.svgHeight > 0, name + ' SVG scene has no visible viewport: ' + JSON.stringify(state));
      assert.ok(state.imageCount > 0 && state.loadedImages === state.imageCount,
        name + ' scene textures did not decode: ' + JSON.stringify(state));
      assert.ok(state.canvasWidth > 0 && state.canvasHeight > 0, name + ' effect canvas has zero size');
      if (name === 'scene-workshop') {
        if (viewport === viewports[0]) await save(page, 'scene-workshop-before-particle-assert-' + viewport.width + 'x' + viewport.height);
        assert.ok(state.frameCount > 0, 'Workshop scene animation loop did not run: ' + JSON.stringify(state));
        assert.ok(state.particleConfig.length > 0, 'Workshop scene particle configuration is empty: ' + JSON.stringify(state));
        assert.deepEqual(errors, [], 'Workshop scene runtime JavaScript errors: ' + JSON.stringify(errors));
        assert.ok(state.paintCalls > 0, 'Workshop particle runtime did not issue any canvas drawing operations: ' + JSON.stringify({ ...state, browserErrors: errors }));
        await page.waitForTimeout(10000);
        const afterSoak = await page.evaluate(() => ({
          width: document.querySelector('#scene-fx').width,
          height: document.querySelector('#scene-fx').height,
          paintCalls: window.__scenePaintCalls,
          frameCount: window.__sceneFrameCount
        }));
        assert.ok(afterSoak.width > 0 && afterSoak.height > 0 &&
          afterSoak.paintCalls > state.paintCalls && afterSoak.frameCount > state.frameCount,
          'Workshop scene particles stopped drawing or animation froze during the 10-second soak: ' +
          JSON.stringify({ before: state, after: afterSoak }));
      }
      assert.deepEqual(errors, [], name + ' scene browser errors');
      if (viewport === viewports[0] && name !== 'scene-workshop') {
        const screenshot = await captureFrame(page);
        assert.ok(screenshot.length > 2000, name + ' scene screenshot is blank');
        await save(page, name + '-' + viewport.width + 'x' + viewport.height);
      }
      pass(name + ' scene assets decoded and SVG/canvas rendered at ' + viewport.width + 'x' + viewport.height);
      await page.close();
    }
  }

  const models = boundaryMode ? ['obj-basic']
    : ['obj-basic', 'obj-textured', 'obj-shared-texture', 'gltf-static', 'gltf-shared-image', 'glb-static'];
  if (boundaryMode || restartAfterWorkshop) {
    const stage = boundaryMode ? 'obj-basic' : 'model group';
    note(`Workshop to ${stage}: ${boundaryMode || 'restart (full suite)'}`);
    if (boundaryMode === 'restart' || (!boundaryMode && restartAfterWorkshop)) {
      const started = performance.now();
      await browser.close();
      browser = await launchBrowser();
      note(`Chromium restarted in ${Math.round(performance.now() - started)} ms`);
    }
    const started = performance.now();
    if (boundaryMode || freshAfterWorkshop) await recordChromiumProcesses('before ' + stage);
    try {
      await renderModels(models);
    } finally {
      note(`${stage} elapsed ${Math.round(performance.now() - started)} ms`);
      if (boundaryMode || freshAfterWorkshop) await recordChromiumProcesses('after ' + stage);
    }
  } else {
    await renderModels(models);
  }
  if (boundaryMode) return;

  // Drive the generated renderers with deterministic display timestamps.
  for (const [name, file] of [
    ['scene-json', path.join(fixtures, 'scene-json', 'index.html')],
    ['gltf-static', path.join(fixtures, 'gltf-static.html')]
  ]) {
    const page = await browser.newPage({ viewport: viewports[0] });
    const errors = [];
    await collectErrors(page, errors);
    await page.addInitScript(() => {
      window.liveDesk = { fps: 120 };
      window.__frames = [];
      window.__draws = 0;
      window.requestAnimationFrame = callback => { window.__frames.push(callback); return window.__frames.length; };
      const clear = CanvasRenderingContext2D.prototype.clearRect;
      CanvasRenderingContext2D.prototype.clearRect = function(...args) {
        window.__draws++;
        return clear.apply(this, args);
      };
      const draw = WebGL2RenderingContext.prototype.drawArrays;
      WebGL2RenderingContext.prototype.drawArrays = function(...args) {
        window.__draws++;
        return draw.apply(this, args);
      };
      HTMLMediaElement.prototype.play = () => Promise.resolve();
    });
    await page.goto(pathToFileURL(file).href, { waitUntil: 'domcontentloaded' });
    const counts = await page.evaluate(() => {
      function advance(refresh, frames, start) {
        const before = window.__draws;
        for (let i = 0; i < frames; i++) {
          const callbacks = window.__frames.splice(0);
          for (const callback of callbacks) callback(start + i * 1000 / refresh);
        }
        return window.__draws - before;
      }
      const first = advance(144, 144, 1000);
      window.liveDesk.fps = 30;
      const second = advance(60, 60, 2000);
      window.liveDesk.fps = 15;
      const third = advance(60, 60, 3000);
      return { first, second, third };
    });
    assert.ok(Math.abs(counts.first - 120) <= 1 && Math.abs(counts.second - 30) <= 1 && Math.abs(counts.third - 15) <= 1,
      name + ' did not honor simulated FPS limits: ' + JSON.stringify(counts));
    assert.deepEqual(errors, [], name + ' FPS scheduling browser errors');
    pass(name + ' honored FPS limits at simulated refresh rates');
    await page.close();
  }

  const surfaceSource = await readFile(path.join(root, 'LiveDeskEngine', 'Engine', 'Surface.cs'), 'utf8');
  const player = surfaceSource.match(/private const string Player = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(player, 'Wallpaper player document is missing');
  const policySource = await readFile(path.join(root, 'LiveDeskEngine', 'Library', 'WallpaperPolicy.cs'), 'utf8');
  const policy = policySource.match(/ContentSecurityPolicy = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  assert.ok(policy, 'Wallpaper content security policy is missing');
  for (const [format, imageName, mime] of [
    ['Lossless WebP', 'standalone.webp', 'image/webp'],
    ['Lossy WebP', 'standalone-lossy.webp', 'image/webp'],
    ['BMP', 'standalone.bmp', 'image/bmp']
  ]) {
    const imageBytes = await readFile(path.join(fixtures, imageName));
    const imagePage = await browser.newPage({ viewport: viewports[0] });
    const imageErrors = [];
    await collectErrors(imagePage, imageErrors);
    await imagePage.route('https://wall.local/**', async route => {
      const requestPath = new URL(route.request().url()).pathname;
      if (requestPath === '/player.html')
        await route.fulfill({ contentType: 'text/html', body: player[1].replace('__POLICY__', policy[1]) });
      else if (requestPath === '/' + imageName)
        await route.fulfill({ contentType: mime, body: imageBytes });
      else await route.abort();
    });
    const playerOptions = imageName.endsWith('.webp') ? '&animated=1' : '';
    await imagePage.goto('https://wall.local/player.html?asset=' + imageName + playerOptions);
    await imagePage.waitForFunction(() => document.querySelector('img')?.complete && document.querySelector('img')?.naturalWidth > 0);
    const imagePixel = await imagePage.evaluate(() => {
      const canvas = document.createElement('canvas');
      canvas.width = 1; canvas.height = 1;
      const context = canvas.getContext('2d');
      context.drawImage(document.querySelector('img'), 0, 0, 1, 1);
      return [...context.getImageData(0, 0, 1, 1).data];
    });
    assert.ok(imagePixel[3] > 0 && imagePixel[0] + imagePixel[1] + imagePixel[2] > 0, format + ' player displayed a blank pixel');
    assert.deepEqual(imageErrors, [], format + ' player browser errors');
    await save(imagePage, imageName.replace('.', '-'));
    pass('Standalone ' + format + ' decoded and displayed through the wallpaper player');
    await imagePage.close();

    const editorImagePage = await browser.newPage({ viewport: viewports[0] });
    const editorImageErrors = [];
    await collectErrors(editorImagePage, editorImageErrors);
    await editorImagePage.route('https://wall.local/**', async route => {
      const requestPath = new URL(route.request().url()).pathname;
      if (requestPath === '/index.html')
        await route.fulfill({ contentType: 'text/html', body: await readFile(path.join(base, 'editor', 'index.html')) });
      else if (requestPath === '/scene.js')
        await route.fulfill({ contentType: 'text/javascript', body: await readFile(path.join(base, 'editor', 'scene.js')) });
      else if (requestPath === '/project.js')
        await route.fulfill({ contentType: 'text/javascript', body: 'window.sceneProject=' + JSON.stringify({
          background: '#000000', layers: [{ kind: 'Image', asset: imageName, x: .5, y: .5,
            scale: 1, opacity: 1, motion: 0, parallax: 0, audio: 0, glow: 0, color: '#ffffff' }]
        }) });
      else if (requestPath === '/' + imageName)
        await route.fulfill({ contentType: mime, body: imageBytes });
      else await route.abort();
    });
    await editorImagePage.goto('https://wall.local/index.html');
    await editorImagePage.waitForFunction(() => document.querySelector('#scene img')?.complete &&
      document.querySelector('#scene img')?.naturalWidth > 0);
    const editorImageVisible = await editorImagePage.evaluate(() => {
      const image = document.querySelector('#scene img');
      const bounds = image.getBoundingClientRect();
      return bounds.width > 0 && bounds.height > 0 && getComputedStyle(image.parentElement).opacity !== '0';
    });
    assert.equal(editorImageVisible, true, 'Editor ' + format + ' layer has no visible bounds');
    assert.deepEqual(editorImageErrors, [], 'Editor ' + format + ' browser errors');
    await save(editorImagePage, 'editor-' + imageName.replace('.', '-'));
    pass('Editor displayed a ' + format + ' image layer');
    await editorImagePage.close();
  }

  for (const [name, asset, flag, mime, sourceFile] of [
    ['Animated WebP', 'animated.webp', 'animated=1', 'image/webp', path.join(fixtures, 'animated.webp')],
    ['GIF', 'pattern.gif', 'gif=1', 'image/gif', path.join(base, 'diagnostic', 'gif', 'pattern.gif')]
  ]) {
    const animatedBytes = await readFile(sourceFile);
    const animatedPage = await browser.newPage({ viewport: viewports[0] });
    const animatedErrors = [];
    await collectErrors(animatedPage, animatedErrors);
    await animatedPage.addInitScript(() => { window.liveDesk = { paused: false }; });
    await animatedPage.route('https://wall.local/**', async route => {
      const requestPath = new URL(route.request().url()).pathname;
      if (requestPath === '/player.html')
        await route.fulfill({ contentType: 'text/html', body: player[1].replace('__POLICY__', policy[1]) });
      else if (requestPath === '/' + asset)
        await route.fulfill({ contentType: mime, body: animatedBytes });
      else await route.abort();
    });
    await animatedPage.goto('https://wall.local/player.html?asset=' + asset + '&' + flag);
    const canDecode = await animatedPage.evaluate(async type =>
      !!globalThis.ImageDecoder && await ImageDecoder.isTypeSupported(type), mime);
    if (canDecode) {
      await animatedPage.waitForSelector('canvas[data-ready]');
      const initial = await animatedPage.evaluate(() =>
        [...document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data]);
      await animatedPage.waitForFunction(previous => {
        const pixel = document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data;
        return pixel.some((value, index) => value !== previous[index]);
      }, initial);
      const pausedPixel = await animatedPage.evaluate(() => {
        window.liveDesk.paused = true;
        window.dispatchEvent(new Event('livedesk'));
        return [...document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data];
      });
      await animatedPage.waitForTimeout(400);
      const stillPaused = await animatedPage.evaluate(() =>
        [...document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data]);
      assert.deepEqual(stillPaused, pausedPixel, name + ' changed while paused');
      await animatedPage.evaluate(() => { window.liveDesk.paused = false; window.dispatchEvent(new Event('livedesk')); });
      await animatedPage.waitForFunction(previous => {
        const pixel = document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data;
        return pixel.some((value, index) => value !== previous[index]);
      }, pausedPixel);
      const hiddenPixel = await animatedPage.evaluate(() => {
        window.dispatchEvent(new Event('pagehide'));
        return [...document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data];
      });
      await animatedPage.waitForTimeout(400);
      const afterHide = await animatedPage.evaluate(() =>
        [...document.querySelector('canvas').getContext('2d').getImageData(0, 0, 1, 1).data]);
      assert.deepEqual(afterHide, hiddenPixel, name + ' continued rendering after pagehide');
      pass(name + ' displayed changing frames, paused and resumed');
    } else {
      await animatedPage.waitForFunction(() => document.querySelector('img')?.complete && document.querySelector('img')?.naturalWidth > 0);
      pass(name + ' fallback decoded; pause behavior was not verified');
    }
    assert.deepEqual(animatedErrors, [], name + ' browser errors');
    await animatedPage.close();
  }

  const audioPage = await browser.newPage({ viewport: viewports[0] });
  const audioErrors = [];
  audioPage.on('pageerror', error => audioErrors.push(String(error)));
  audioPage.on('console', message => {
    if (message.type() === 'error' && !/audio|decode/i.test(message.text())) audioErrors.push(message.text());
  });
  await audioPage.addInitScript(() => {
    window.liveDesk = { volume: 0, paused: true };
    window.__sceneAudioPlays = [];
    HTMLMediaElement.prototype.play = function() {
      window.__sceneAudioPlays.push(this.volume);
      return Promise.resolve();
    };
  });
  await audioPage.goto(pathToFileURL(path.join(fixtures, 'scene-workshop', 'index.html')).href,
    { waitUntil: 'domcontentloaded' });
  const audioState = await audioPage.evaluate(() => {
    const elements = [...document.querySelectorAll('.scene-audio')];
    const tracks = elements.length;
    const before = window.__sceneAudioPlays.length;
    const pausedBefore = elements.every(audio => audio.paused);
    window.liveDesk.paused = false;
    window.dispatchEvent(new Event('livedesk'));
    window.dispatchEvent(new Event('livedesk'));
    return { tracks, before, pausedBefore, autoplay: elements.some(audio => audio.autoplay), volumes: window.__sceneAudioPlays };
  });
  assert.ok(audioState.tracks > 0, 'Scene audio fixture has no tracks');
  assert.equal(audioState.autoplay, false, 'Scene audio bypasses the initial pause via autoplay');
  assert.equal(audioState.pausedBefore, true, 'Scene audio was playing while initially paused');
  assert.equal(audioState.before, 0, 'Scene audio started while initially paused');
  assert.equal(audioState.volumes.length, audioState.tracks, 'Scene audio did not start exactly once after resuming');
  assert.ok(audioState.volumes.every(volume => volume === 0), 'Scene audio ignored the initial muted volume');
  assert.deepEqual(audioErrors, [], 'Scene audio browser errors');
  pass('Scene audio honored initial mute and paused start');
  await audioPage.close();
}

try {
  const started = performance.now();
  if (objBasicOnly) await renderModels(['obj-basic']);
  else await renderSuite();
  if (!objBasicOnly && !boundaryMode && restartAfterWorkshop)
    note(`Full suite elapsed ${Math.round(performance.now() - started)} ms`);
} catch (error) {
  report.push('FAIL ' + String(error?.stack || error));
  throw error;
} finally {
  await browser.close();
  await mkdir(output, { recursive: true });
  await writeFile(path.join(output, 'visual-report.txt'), report.join('\n') + '\n');
}
