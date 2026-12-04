'use strict';

const scene = document.querySelector('#scene');
const fallback = {fps: 60, quality: 1, speed: 1, x: .5, y: .5, audio: 0, paused: false, volume: 0};
let project = window.sceneProject;
let serialized = '';
let layers = [];
let last = 0;
let time = 0;
let locale;

function random(seed) {
  const value = Math.sin(seed * 127.1) * 43758.5453;
  return value - Math.floor(value);
}

function error(node, message) {
  if (!node.isConnected) return;
  const note = document.createElement('div');
  note.className = 'error';
  note.textContent = String(message);
  node.append(note);
}

function compile(gl, type, text) {
  const shader = gl.createShader(type);
  gl.shaderSource(shader, text);
  gl.compileShader(shader);
  if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
    const message = gl.getShaderInfoLog(shader);
    gl.deleteShader(shader);
    throw new Error(message);
  }
  return shader;
}

async function initShader(layer) {
  const response = await fetch(layer.config.asset);
  if (!response.ok) throw new Error('Shader file unavailable');
  const source = await response.text();
  if (!layer.node.isConnected) return;
  const gl = layer.content.getContext('webgl', {alpha: true, antialias: false});
  if (!gl) throw new Error('WebGL unavailable');
  layer.gl = gl;
  const vertex = compile(gl, gl.VERTEX_SHADER, 'attribute vec2 a_position; void main(){gl_Position=vec4(a_position,0.,1.);}');
  const fragment = compile(gl, gl.FRAGMENT_SHADER, source);
  const program = gl.createProgram();
  gl.attachShader(program, vertex);
  gl.attachShader(program, fragment);
  gl.linkProgram(program);
  gl.deleteShader(vertex);
  gl.deleteShader(fragment);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
  gl.useProgram(program);
  const buffer = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, -1,1, 1,1]), gl.STATIC_DRAW);
  const position = gl.getAttribLocation(program, 'a_position');
  gl.enableVertexAttribArray(position);
  gl.vertexAttribPointer(position, 2, gl.FLOAT, false, 0, 0);
  layer.uniforms = Object.fromEntries(['u_resolution','u_time','u_mouse','u_audio'].map(name =>
    [name, gl.getUniformLocation(program, name)]));
}

function create(config) {
  const node = document.createElement('div');
  node.className = 'layer';
  const tag = {Image: 'img', Video: 'video', Text: 'div', Clock: 'div'}[config.kind] || 'canvas';
  const content = document.createElement(tag);
  node.append(content);
  scene.append(node);
  const layer = {config, node, content};
  if (tag === 'video') {
    content.muted = true;
    content.autoplay = true;
    content.loop = true;
    content.playsInline = true;
  }
  if (tag === 'video' || tag === 'img') {
    content.addEventListener('error', () => error(node, 'Unsupported or damaged asset'));
    content.src = config.asset;
  }
  if (tag === 'div') content.className = 'text';
  if (tag === 'canvas' && config.kind !== 'GLSL') layer.ctx = content.getContext('2d');
  if (config.kind === 'GLSL') initShader(layer).catch(reason => error(node, reason));
  return layer;
}

function release(layer) {
  if (layer.content instanceof HTMLVideoElement) {
    layer.content.pause();
    layer.content.removeAttribute('src');
    layer.content.load();
  }
  layer.gl?.getExtension('WEBGL_lose_context')?.loseContext();
  layer.node.remove();
}

function load(next) {
  if (!next || !Array.isArray(next.layers)) return;
  const check = JSON.stringify(next);
  if (check === serialized) return;
  serialized = check;
  project = next;
  scene.style.backgroundColor = project.background;
  const available = [...layers];
  layers = project.layers.map(config => {
    const index = available.findIndex(layer => layer.config.kind === config.kind && layer.config.asset === config.asset);
    if (index < 0) return create(config);
    const [layer] = available.splice(index, 1);
    layer.config = config;
    return layer;
  });
  available.forEach(release);
  layers.forEach(layer => scene.append(layer.node));
}

function sizeCanvas(canvas, quality) {
  const pixelRatio = Math.min(2, devicePixelRatio) * quality;
  const w = Math.max(1, Math.floor(canvas.clientWidth * pixelRatio));
  const h = Math.max(1, Math.floor(canvas.clientHeight * pixelRatio));
  if (canvas.width !== w || canvas.height !== h) {
    canvas.width = w;
    canvas.height = h;
  }
  return [w, h];
}

function drawEffects(layer, w, h, t, state) {
  const {ctx, config: c} = layer;
  ctx.clearRect(0, 0, w, h);
  ctx.fillStyle = c.color;
  ctx.strokeStyle = c.color;
  ctx.globalAlpha = .7;
  if (c.kind === 'Fog') {
    for (let i = 0; i < 6; i++) {
      const x = (random(i * 3 + 8) + t * (.014 + i * .002)) % 1.4 * w - .2 * w;
      const y = h * (.4 + random(i + 99) * .45);
      const radius = w * (.15 + random(i) * .22);
      const gradient = ctx.createRadialGradient(x, y, 0, x, y, radius);
      gradient.addColorStop(0, c.color + '70');
      gradient.addColorStop(1, c.color + '00');
      ctx.fillStyle = gradient;
      ctx.fillRect(x - radius, y - radius, radius * 2, radius * 2);
    }
    return;
  }
  if (c.kind === 'Water') {
    for (let row = 0; row < 20; row++) {
      const bias = row / 20;
      ctx.globalAlpha = .12 + bias * .5;
      ctx.lineWidth = 1 + bias * 2;
      ctx.beginPath();
      for (let x = 0; x <= w + 12; x += 12) {
        const y = h * (.42 + bias * .64) + Math.sin(x / w * 18 - t * 1.6 + row * .7) *
          h * (.007 + bias * .02 + state.audio * c.audio * .01);
        if (x === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
      }
      ctx.stroke();
    }
    return;
  }
  if (c.kind === 'Aurora') {
    ctx.globalAlpha = .16 + state.audio * c.audio * .08;
    for (let band = 0; band < 5; band++) {
      const gradient = ctx.createLinearGradient(0, h * (.18 + band * .07), 0, h * (.8 + band * .025));
      gradient.addColorStop(0, '#45f5bd00');
      gradient.addColorStop(.45, band % 2 ? '#6d7dff99' : '#42f5c899');
      gradient.addColorStop(1, '#b36bff00');
      ctx.fillStyle = gradient;
      ctx.beginPath();
      ctx.moveTo(0, h * (.35 + band * .045));
      for (let x = 0; x <= w + 16; x += 16) {
        const y = h * (.34 + band * .045) + Math.sin(x / w * 5 + t * (.45 + band * .08)) * h * (.09 + band * .008);
        ctx.lineTo(x, y);
      }
      ctx.lineTo(w, h * .88);
      ctx.lineTo(0, h * .88);
      ctx.closePath();
      ctx.fill();
    }
    return;
  }
  const count = Math.floor((c.kind === 'Stars' ? 220 : c.kind === 'Fireflies' ? 48 : 150) * state.quality);
  if (c.kind === 'Stars' || c.kind === 'Galaxy' || c.kind === 'Fireflies') {
    for (let i = 0; i < count; i++) {
      const seed = i + 17;
      const angle = random(seed * 2) * Math.PI * 2;
      const radius = c.kind === 'Galaxy' ? Math.sqrt(random(seed * 3)) * .48 : random(seed * 3);
      const spiral = c.kind === 'Galaxy' ? radius * 7 + t * .08 : 0;
      const x = w * (.5 + Math.cos(angle + spiral) * radius);
      const y = h * (.5 + Math.sin(angle + spiral) * radius * h / w);
      const pulse = .35 + .65 * (.5 + .5 * Math.sin(t * (1 + random(seed) * 2) + seed));
      const size = c.kind === 'Fireflies' ? 2 + random(seed * 4) * 5 : 1 + random(seed * 4) * (c.kind === 'Galaxy' ? 2.8 : 2);
      ctx.globalAlpha = (c.kind === 'Fireflies' ? .35 : .45) * pulse;
      ctx.fillStyle = c.kind === 'Fireflies' ? '#b9ff79' : c.kind === 'Galaxy' ? '#d9c7ff' : '#ffffff';
      if (c.kind === 'Fireflies') {
        ctx.shadowBlur = size * 5;
        ctx.shadowColor = '#aaff65';
      }
      ctx.beginPath();
      ctx.arc(x, y, size * (1 + state.audio * c.audio * .25), 0, Math.PI * 2);
      ctx.fill();
      ctx.shadowBlur = 0;
    }
    return;
  }
  const rain = c.kind === 'Rain';
  const snow = c.kind === 'Snow';
  for (let i = 0; i < count; i++) {
    const speed = .025 + random(i + 9) * (rain ? .67 : .12);
    const x = (random(i * 7 + 20) + Math.sin(t * .55 + i) * (snow ? .035 : .012)) * w;
    const y = ((random(i * 3 + 44) + t * speed) % 1) * h;
    const radius = (1 + random(i + 5) * 3) * (1 + state.audio * c.audio);
    ctx.globalAlpha = .25 + random(i + 78) * .65;
    ctx.beginPath();
    if (rain) {
      ctx.moveTo(x, y);
      ctx.lineTo(x - 7, y + 8 + radius * 6);
      ctx.stroke();
    } else {
      ctx.arc(x, y, radius, 0, Math.PI * 2);
      ctx.fill();
    }
  }
}

function frame(stamp) {
  requestAnimationFrame(frame);
  const state = window.liveDesk || fallback;
  if (state.paused) { last = stamp; return; }
  if (state.fps && stamp - last < 1000 / state.fps - 1) return;
  time += Math.min(.1, (stamp - last) / 1000) * state.speed;
  last = stamp;
  for (const layer of layers) {
    const c = layer.config;
    const t = time * c.motion;
    const shiftX = (c.x - .5) * innerWidth + (state.x - .5) * c.parallax * 130 + Math.sin(t * 2) * c.motion * 10;
    const shiftY = (c.y - .5) * innerHeight + (state.y - .5) * c.parallax * 100 + Math.cos(t * 2) * c.motion * 10;
    const scale = c.scale * (1 + state.audio * c.audio * .2);
    layer.node.style.opacity = c.opacity;
    layer.node.style.filter = c.glow ? `drop-shadow(0 0 ${c.glow * 18}px ${c.color})` : '';
    layer.node.style.transform = `translate(${shiftX}px,${shiftY}px) scale(${scale})`;
    if (c.kind === 'Text' || c.kind === 'Clock') {
      const text = layer.content;
      text.style.color = c.color;
      text.style.transform = 'translate(-50%,-50%)';
      const date = c.kind === 'Clock' ? new Date() : null;
      const value = date ? date.toLocaleTimeString(locale, {hour:'2-digit', minute:'2-digit'}) +
        '\n' + date.toLocaleDateString(locale, {dateStyle:'medium'}) : c.text;
      if (text.textContent !== value) text.textContent = value;
    } else if (layer.gl && layer.uniforms) {
      const [w, h] = sizeCanvas(layer.content, state.quality);
      const {gl, uniforms: u} = layer;
      gl.viewport(0, 0, w, h);
      gl.uniform2f(u.u_resolution, w, h);
      gl.uniform1f(u.u_time, t);
      gl.uniform2f(u.u_mouse, state.x, 1 - state.y);
      gl.uniform1f(u.u_audio, state.audio);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    } else if (layer.ctx) {
      const [w, h] = sizeCanvas(layer.content, state.quality);
      drawEffects(layer, w, h, t, state);
    }
  }
}

window.chrome?.webview?.addEventListener('message', event => {
  if (event.data?.project) load(event.data.project);
  if (event.data?.language) locale = event.data.language;
});
load(project);
requestAnimationFrame(frame);
