'use strict';

const scene = document.querySelector('#scene');
const fallback = {fps: 60, quality: 1, speed: 1, x: .5, y: .5, audio: 0, paused: false, volume: 0};
let project = window.sceneProject;
let serialized = '';
let layers = [];
let last = 0;
let nextFrame = 0;
let frameLimit = null;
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
  const tag = {Image: 'img', Video: 'video', Text: 'div', Clock: 'div', Date: 'div', Calendar: 'div', Countdown: 'div'}[config.kind] || 'canvas';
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
  if (tag === 'div') content.className = config.kind === 'Calendar' ? 'calendar-widget' : config.kind === 'Date' ? 'date-widget' : config.kind === 'Countdown' ? 'countdown-widget' : 'text';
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

const EXTENDED_EFFECTS = new Set(["Bubbles","Embers","Smoke","Clouds","Lightning","Comets","MeteorShower","Plasma","Lava","Matrix","DigitalRain","Circuit","HexGrid","Waveform","Equalizer","Rings","Ripples","Vortex","Tunnel","Fractal","Mandala","NeonGrid","CityLights","Ocean","Underwater","Leaves","Petals","Sakura","Dandelions","Dust","Confetti","Bokeh","Geometric","Orbs","Energy","Spectrum"]);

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
  const kind = c.kind;
  if (EXTENDED_EFFECTS.has(kind)) {
    const n = Math.floor((kind === "Matrix" || kind === "DigitalRain" ? 42 : 72) * state.quality);
    const glow = (color, blur = 12) => { ctx.shadowColor = color; ctx.shadowBlur = blur; };
    if (["Smoke","Clouds","Plasma","Lava","Ocean","Underwater","Energy"].includes(kind)) {
      const colors = kind === "Lava" ? ["#ff3b18","#ffb02e"] : kind === "Ocean" || kind === "Underwater" ? ["#087eaa","#42e6ce"] : kind === "Energy" ? ["#f65cff","#5af4ff"] : ["#6178ff","#54e8c0"];
      for (let i = 0; i < 9; i++) {
        const x = (random(i + 12) * 1.5 - .25 + t * (kind === "Smoke" ? .012 : .004)) % 1.5 * w;
        const y = h * (.18 + random(i + 33) * .68) + Math.sin(t * .35 + i) * h * .04;
        const radius = w * (.12 + random(i + 4) * .18);
        const g = ctx.createRadialGradient(x,y,0,x,y,radius);
        g.addColorStop(0, colors[i % 2] + (kind === "Smoke" ? "55" : "88"));
        g.addColorStop(1, colors[i % 2] + "00");
        ctx.fillStyle = g;
        ctx.fillRect(x-radius,y-radius,radius*2,radius*2);
      }
      return;
    }
    if (kind === "Matrix" || kind === "DigitalRain") {
      ctx.font = Math.max(10, Math.floor(w / 75)) + "px monospace";
      ctx.fillStyle = kind === "Matrix" ? "#65ff9a" : c.color;
      for (let i = 0; i < 48; i++) {
        const x = i * w / 48;
        const y = ((random(i + 90) * h + t * (55 + random(i) * 100)) % (h + 160)) - 100;
        ctx.globalAlpha = .25 + random(i + 3) * .7;
        for (let j = 0; j < 5; j++) ctx.fillText(kind === "Matrix" ? String.fromCharCode(0x30a0 + Math.floor(random(i*j+7)*90)) : (random(i*j+8) > .5 ? "1" : "0"), x, y - j * 18);
      }
      return;
    }
    if (kind === "Waveform" || kind === "Equalizer" || kind === "Spectrum") {
      const bars = 64;
      ctx.lineWidth = kind === "Waveform" ? 2.5 : 1;
      ctx.strokeStyle = c.color;
      ctx.fillStyle = c.color;
      glow(c.color, 14);
      if (kind === "Waveform") {
        ctx.beginPath();
        for (let i = 0; i <= bars * 3; i++) {
          const x = i / (bars * 3) * w;
          const y = h * .5 + Math.sin(i * .09 + t * 3) * h * (.08 + state.audio * c.audio * .24) * Math.sin(i / (bars*3) * Math.PI);
          if (!i) ctx.moveTo(x,y); else ctx.lineTo(x,y);
        }
        ctx.stroke();
      } else {
        for (let i = 0; i < bars; i++) {
          const value = .08 + random(i + Math.floor(t * 4)) * .72 + state.audio * c.audio * .5;
          const bh = Math.min(.95, value) * h * .65;
          const x = i * w / bars;
          ctx.globalAlpha = .45 + value * .5;
          ctx.fillRect(x, h - bh, Math.max(1,w/bars-2), bh);
        }
      }
      ctx.shadowBlur = 0;
      return;
    }
    if (["Rings","Ripples","Vortex","Tunnel","Mandala","Fractal","Geometric","NeonGrid","HexGrid","Circuit"].includes(kind)) {
      ctx.strokeStyle = c.color;
      ctx.fillStyle = c.color;
      ctx.lineWidth = kind === "Circuit" ? 2 : 1.4;
      glow(c.color, 10);
      const cx = w/2, cy = h/2;
      if (kind === "NeonGrid") {
        for(let i=-12;i<=12;i++){ctx.beginPath();ctx.moveTo(cx+i*42,0);ctx.lineTo(cx+i*42,h);ctx.stroke();ctx.beginPath();ctx.moveTo(0,cy+i*42);ctx.lineTo(w,cy+i*42);ctx.stroke();}
      } else if (kind === "HexGrid" || kind === "Circuit") {
        const step=kind==="HexGrid"?42:80;
        for(let y=0;y<h+step;y+=step) for(let x=0;x<w+step;x+=step) {
          ctx.beginPath();
          if(kind==="HexGrid"){for(let a=0;a<6;a++){const px=x+Math.cos(a*Math.PI/3)*20,py=y+Math.sin(a*Math.PI/3)*20;if(!a)ctx.moveTo(px,py);else ctx.lineTo(px,py);}ctx.closePath();ctx.stroke();}
          else {ctx.moveTo(x,y);ctx.lineTo(x+step*.5,y);ctx.lineTo(x+step*.5,y+step*.5);ctx.lineTo(x+step,y+step*.5);ctx.stroke();}
        }
      } else {
        const rings = kind==="Mandala"||kind==="Fractal"?12:18;
        for(let i=0;i<rings;i++){
          const radius = (i+1)/rings*Math.min(w,h)*.48;
          const rotation=t*(kind==="Vortex"?.3:.08)+i*.03;
          ctx.globalAlpha=.15+i/rings*.65;
          ctx.beginPath();
          if(kind==="Mandala"||kind==="Fractal"||kind==="Geometric"){
            const sides=kind==="Mandala"?12:kind==="Fractal"?3:6;
            for(let j=0;j<=sides;j++){const a=j*Math.PI*2/sides+rotation;const rr=radius*(kind==="Fractal"&&j%2?.55:1);const x=cx+Math.cos(a)*rr,y=cy+Math.sin(a)*rr;if(!j)ctx.moveTo(x,y);else ctx.lineTo(x,y);}
          } else ctx.arc(cx,cy,radius,0,Math.PI*2);
          ctx.stroke();
        }
      }
      ctx.shadowBlur=0;
      return;
    }
    if (kind === "Lightning") {
      for(let bolt=0;bolt<3;bolt++){
        let x=w*(.2+random(bolt+Math.floor(t*1.5))*.6), y=0;
        ctx.beginPath();ctx.moveTo(x,y);
        while(y<h*.8){x+=(random(Math.floor(y)+bolt+Math.floor(t*3))-.5)*w*.12;y+=h*.09;ctx.lineTo(x,y);}
        ctx.strokeStyle="#b9eaff";ctx.lineWidth=2+state.audio*c.audio*3;glow("#72caff",18);ctx.stroke();
      }
      ctx.shadowBlur=0;return;
    }
    if (kind === "CityLights") {
      for(let i=0;i<60;i++){const x=i*w/60,y=h*(.55+random(i+8)*.35),height=h*(.04+random(i+9)*.25);ctx.globalAlpha=.3+random(i+Math.floor(t*2))*.7;ctx.fillStyle=i%3?"#ffd879":"#83dfff";ctx.fillRect(x,y-height,Math.max(2,w/80),height);}
      return;
    }
    for(let i=0;i<n;i++){
      const seed=i+Math.floor(t*(kind==="Embers"||kind==="Comets"||kind==="MeteorShower"?5:1));
      let x=random(seed*7+21)*w, y=((random(seed*3+44)+t*(kind==="Bubbles"?.06:kind==="Embers"?.11:.025))%1)*h;
      const radius=2+random(seed+5)*7;
      if(kind==="Bubbles"){y=h-(y%h);ctx.globalAlpha=.2+random(seed+3)*.5;ctx.strokeStyle="#a5f2ff";ctx.beginPath();ctx.arc(x,y,radius,0,Math.PI*2);ctx.stroke();continue;}
      if(kind==="Comets"||kind==="MeteorShower"){ctx.strokeStyle="#d8eaff";ctx.lineWidth=1+radius/3;ctx.globalAlpha=.7;ctx.beginPath();ctx.moveTo(x,y);ctx.lineTo(x-w*.07,y+h*.06);ctx.stroke();continue;}
      if(kind==="Leaves"||kind==="Petals"||kind==="Sakura"||kind==="Dandelions"){ctx.save();ctx.translate(x,y);ctx.rotate(t*.4+random(seed)*6);ctx.fillStyle=kind==="Leaves"?"#83c96b":kind==="Dandelions"?"#fff4ad":"#ffb8d5";ctx.globalAlpha=.5+random(seed+2)*.5;ctx.beginPath();ctx.ellipse(0,0,radius*1.7,radius*.7,0,0,Math.PI*2);ctx.fill();ctx.restore();continue;}
      if(kind==="Confetti"){ctx.fillStyle=["#ff6584","#ffd166","#6ee7d2","#8f91ff"][i%4];ctx.globalAlpha=.8;ctx.save();ctx.translate(x,y);ctx.rotate(t+i);ctx.fillRect(-radius,-radius/2,radius*2,radius);ctx.restore();continue;}
      if(kind==="Bokeh"||kind==="Orbs"){const g=ctx.createRadialGradient(x,y,0,x,y,radius*4);g.addColorStop(0,c.color+"aa");g.addColorStop(1,c.color+"00");ctx.fillStyle=g;ctx.globalAlpha=.65;ctx.beginPath();ctx.arc(x,y,radius*4,0,Math.PI*2);ctx.fill();continue;}
      if(kind==="Dust"){ctx.fillStyle="#ffffff";ctx.globalAlpha=.2+random(seed)*.5;ctx.fillRect(x,y,1.5,1.5);continue;}
      if(kind==="Embers"){ctx.fillStyle="#ff9b43";glow("#ff632e",12);} else {ctx.fillStyle=c.color;glow(c.color,8);}
      ctx.globalAlpha=.35+random(seed+8)*.6;
      ctx.beginPath();ctx.arc(x,y,radius*(1+state.audio*c.audio*.2),0,Math.PI*2);ctx.fill();ctx.shadowBlur=0;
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

function calendarText(date) {
  const year = date.getFullYear(), month = date.getMonth();
  const heading = date.toLocaleDateString(locale, {month: 'long', year: 'numeric'});
  const firstDay = (new Date(year, month, 1).getDay() + 6) % 7;
  const days = new Date(year, month + 1, 0).getDate();
  const weekdays = Array.from({length: 7}, (_, i) =>
    new Date(2024, 0, 1 + i).toLocaleDateString(locale, {weekday: 'short'}));
  const cells = Array(firstDay).fill('  ');
  for (let day = 1; day <= days; day++) cells.push(String(day).padStart(2, ' '));
  while (cells.length % 7) cells.push('  ');
  const rows = [];
  for (let i = 0; i < cells.length; i += 7) rows.push(cells.slice(i, i + 7).join(' '));
  return heading + '\n' + weekdays.join(' ') + '\n' + rows.join('\n');
}

function frame(stamp) {
  requestAnimationFrame(frame);
  const state = window.liveDesk || fallback;
  if (state.paused) { last = stamp; nextFrame = stamp; return; }
  if (state.fps !== frameLimit) { frameLimit = state.fps; nextFrame = stamp; }
  if (state.fps) {
    const interval = 1000 / state.fps;
    if (stamp + 0.01 < nextFrame) return;
    if (stamp - nextFrame > interval) nextFrame = stamp;
    nextFrame += interval;
  }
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
    if (c.kind === 'Text' || c.kind === 'Clock' || c.kind === 'Date' || c.kind === 'Calendar' || c.kind === 'Countdown') {
      const text = layer.content;
      text.style.color = c.color;
      text.style.transform = 'translate(-50%,-50%)';
      const date = new Date();
      let value = c.text;
      if (c.kind === 'Clock') value = date.toLocaleTimeString(locale, {hour:'2-digit', minute:'2-digit'}) +
        '\n' + date.toLocaleDateString(locale, {dateStyle:'medium'});
      else if (c.kind === 'Date') value = date.toLocaleDateString(locale, {weekday:'long', year:'numeric', month:'long', day:'numeric'});
      else if (c.kind === 'Calendar') value = calendarText(date);
      else if (c.kind === 'Countdown') {
        const target = new Date(c.targetDate + 'T00:00:00');
        const remaining = Math.max(0, target.getTime() - date.getTime());
        const days = Math.floor(remaining / 86400000);
        const hours = Math.floor(remaining % 86400000 / 3600000);
        const minutes = Math.floor(remaining % 3600000 / 60000);
        const seconds = Math.floor(remaining % 60000 / 1000);
        value = locale === 'ru' ? days + ' д  ' + hours + ' ч  ' + minutes + ' мин  ' + seconds + ' с'
          : days + ' d  ' + hours + ' h  ' + minutes + ' m  ' + seconds + ' s';
      }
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
