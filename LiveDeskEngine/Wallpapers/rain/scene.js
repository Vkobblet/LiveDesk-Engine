'use strict';

const canvas = document.querySelector('canvas');
const scene = document.body.dataset.scene;
const ctx = scene === 'prism' ? null : canvas.getContext('2d', {alpha: false});
const pointer = {x: .5, y: .5};
const tau = Math.PI * 2;
let gl, uniform, last = 0, time = 0, nextFrame = 0, frameLimit = null;

window.addEventListener('pointermove', event => {
  pointer.x = event.clientX / innerWidth;
  pointer.y = event.clientY / innerHeight;
});

function hash(seed) {
  const n = Math.sin(seed * 132.37) * 43758.5453;
  return n - Math.floor(n);
}

function backdrop(w, h, x, y, radius, near, far) {
  const g = ctx.createRadialGradient(x, y, 0, x, y, radius);
  g.addColorStop(0, near);
  g.addColorStop(1, far);
  ctx.fillStyle = g;
  ctx.fillRect(0, 0, w, h);
}

function orbital(w, h, t, s) {
  const x = w * (.59 + (s.x - .5) * .07);
  const y = h * (.49 + (s.y - .5) * .08);
  const r = Math.min(w, h) * .15;
  backdrop(w, h, x, y, w * .58, '#442761', '#060814');
  for (let i = 1; i < 250 * s.quality; i++) {
    const sx = ((hash(i * 3) + t * .0012 * (1 + hash(i))) % 1) * w;
    const sy = hash(i * 3 + 1) * h;
    ctx.globalAlpha = .25 + .62 * hash(i * 3 + 2) * (1 + Math.sin(t + i) * .2);
    ctx.fillStyle = i % 8 ? '#e5e2ff' : '#77ccff';
    ctx.fillRect(sx, sy, 1 + hash(i + 11) * 2, 1 + hash(i + 11) * 2);
  }
  ctx.globalAlpha = 1;
  ctx.save();
  ctx.translate(x, y);
  ctx.rotate(-.33);
  for (let i = 0; i < 13; i++) {
    ctx.strokeStyle = i % 3 ? '#91b6f829' : '#db9dff66';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.ellipse(0, 0, r * (1.38 + i * .07), r * (.38 + i * .02), 0, 0, tau);
    ctx.stroke();
  }
  const sphere = ctx.createRadialGradient(-r*.39, -r*.45, 0, 0, 0, r);
  sphere.addColorStop(0, '#e7b9ff');
  sphere.addColorStop(.44, '#8454be');
  sphere.addColorStop(.84, '#29214c');
  sphere.addColorStop(1, '#101327');
  ctx.fillStyle = sphere;
  ctx.beginPath();
  ctx.arc(0, 0, r, 0, tau);
  ctx.fill();
  for (let i = 0; i < 13; i++) {
    ctx.strokeStyle = i % 3 ? '#94cbff55' : '#e9b7ffbb';
    ctx.beginPath();
    ctx.ellipse(0, 0, r * (1.38 + i * .07), r * (.38 + i * .02), 0, 0, Math.PI);
    ctx.stroke();
  }
  const a = t * .31;
  ctx.fillStyle = '#fff2ff';
  ctx.beginPath();
  ctx.arc(Math.cos(a) * r * 2.14, Math.sin(a) * r * .6, r * .05, 0, tau);
  ctx.fill();
  ctx.restore();
}

function rain(w, h, t, s) {
  const horizon = h * .69;
  backdrop(w, h, w*.61, horizon, w*.73, '#281956', '#050915');
  for (let layer=0; layer<2; layer++) {
    for (let i=0; i<20; i++) {
      const x = i*w/19 + (s.x-.5)*w*(.04+layer*.025);
      const bw = w*(.025+hash(i+6)*.04);
      const bh = h*(.10+hash(i*5+layer*17)*(.23+layer*.21));
      ctx.fillStyle = layer ? '#101025' : '#171836';
      ctx.fillRect(x,horizon-bh,bw,bh);
      for (let row=0; row<8; row++) {
        if (hash(i*27+row+layer) > .55) {
          ctx.fillStyle = i%3 ? '#4c9dfd80' : '#e865d9b0';
          ctx.fillRect(x+bw*.18,horizon-bh+bh*.12+row*bh*.10,bw*.58,Math.max(1,bh*.018));
        }
      }
    }
  }
  ctx.fillStyle = '#090918';
  ctx.fillRect(0,horizon,w,h-horizon);
  for (let i=0;i<42;i++) {
    const x = hash(i+2)*w;
    const y = horizon+hash(i+210)*(h-horizon);
    ctx.strokeStyle = i%3 ? '#226bff50' : '#e95adb65';
    ctx.lineWidth = 1 + (y-horizon)/h*9;
    ctx.beginPath(); ctx.moveTo(x,y); ctx.lineTo(x+w*hash(i+52)*.06,y); ctx.stroke();
  }
  for (let i=0; i<175*s.quality; i++) {
    const speed = .18 + hash(i+70)*.52;
    const y = ((hash(i+17)+t*speed)%1)*h;
    const x = hash(i)*w-y*.14;
    const len = h*(.014+hash(i+91)*.038);
    ctx.strokeStyle = i%4 ? '#8ebdff48' : '#f48cff68';
    ctx.lineWidth = 1;
    ctx.beginPath(); ctx.moveTo(x,y); ctx.lineTo(x-len*.14,y+len); ctx.stroke();
  }
}

function spectrum(w, h, t, s) {
  const x = w*(.5+(s.x-.5)*.07);
  const y = h*(.5+(s.y-.5)*.07);
  const r = Math.min(w,h)*.18;
  backdrop(w,h,x,y,r*4.6,'#2e2059','#090b1b');
  for(let k=0;k<5;k++) {
    ctx.strokeStyle = '#ad9bff23';
    ctx.beginPath(); ctx.arc(x,y,r*(.7+k*.26),0,tau); ctx.stroke();
  }
  ctx.lineCap = 'round';
  for(let i=0;i<112;i++) {
    const angle=i/112*tau+t*.07;
    const length=r*(.12 + (.5+.5*Math.sin(i*.19+t*3.2))*(.11+s.audio*.73)+hash(i+12)*.21);
    ctx.strokeStyle = `hsl(${199+i*1.03+t*7} 95% 70%)`;
    ctx.lineWidth=Math.max(1,r*.026);
    ctx.beginPath();
    ctx.moveTo(x+Math.cos(angle)*r,y+Math.sin(angle)*r);
    ctx.lineTo(x+Math.cos(angle)*(r+length),y+Math.sin(angle)*(r+length));
    ctx.stroke();
  }
  const core = ctx.createRadialGradient(x,y,0,x,y,r*.73);
  core.addColorStop(0,'#c899ff'); core.addColorStop(1,'#43278000');
  ctx.fillStyle=core; ctx.beginPath();ctx.arc(x,y,r*.73,0,tau);ctx.fill();
}

function setupPrism() {
  gl = canvas.getContext('webgl', {alpha:false,antialias:false});
  if (!gl) {
    const ctx2 = canvas.getContext('2d');
    if (ctx2) { ctx2.fillStyle = '#14152b'; ctx2.fillRect(0, 0, canvas.width, canvas.height); }
    return;
  }
  function compile(type, source) {
    const shader = gl.createShader(type);
    gl.shaderSource(shader,source);
    gl.compileShader(shader);
    if (!gl.getShaderParameter(shader,gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(shader));
    return shader;
  }
  const vertex = 'attribute vec2 pos;void main(){gl_Position=vec4(pos,0.,1.);}';
  const fragment = `
    precision highp float;
    uniform vec2 resolution, pointer;
    uniform float time, audio;
    mat2 rot(float a){float c=cos(a),s=sin(a);return mat2(c,-s,s,c);}
    float shape(vec3 p){
      p.xz=rot(time*.28+pointer.x)*p.xz;
      p.yz=rot(.45+pointer.y*.8)*p.yz;
      vec3 q=abs(p);
      return (q.x+q.y+q.z-(1.02+audio*.12))*.57735;
    }
    void main(){
      vec2 uv=(2.*gl_FragCoord.xy-resolution)/resolution.y;
      vec3 ray=normalize(vec3(uv,2.4)), eye=vec3(0.,0.,-3.8);
      float travel=0., gap=1., aura=0.;
      vec3 p;
      for(int i=0;i<52;i++){
        p=eye+ray*travel; gap=shape(p);
        aura+=.009*exp(-abs(gap)*9.);
        if(gap<.002||travel>9.)break;
        travel+=max(gap,.004);
      }
      float grid=(1.-smoothstep(.065,.12,length(fract(uv*24.)-.5)))*.10;
      vec3 color=mix(vec3(.025,.035,.09),vec3(.13,.12,.28),exp(-dot(uv,uv)*.75));
      color+=grid+vec3(.31,.24,.8)*aura;
      if(gap<.003){
        float d=.004;
        vec3 n=normalize(vec3(shape(p+vec3(d,0,0))-shape(p-vec3(d,0,0)),
          shape(p+vec3(0,d,0))-shape(p-vec3(0,d,0)),
          shape(p+vec3(0,0,d))-shape(p-vec3(0,0,d))));
        float f=pow(1.-max(dot(n,-ray),0.),2.);
        float shine=pow(max(dot(reflect(ray,n),normalize(vec3(-.6,.7,-.8))),0.),16.);
        vec3 glass=.38+.37*cos(vec3(0.,2.,4.)+p.y*2.4+p.x*1.6+time*.4);
        color=mix(color,glass,.46)+f*vec3(.58,.46,.92)+shine*.8;
      }
      gl_FragColor=vec4(color,1.);
    }
  `;
  const program = gl.createProgram();
  gl.attachShader(program,compile(gl.VERTEX_SHADER,vertex));
  gl.attachShader(program,compile(gl.FRAGMENT_SHADER,fragment));
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program,gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
  gl.useProgram(program);
  const data=gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER,data);
  gl.bufferData(gl.ARRAY_BUFFER,new Float32Array([-1,-1,1,-1,-1,1,1,1]),gl.STATIC_DRAW);
  const position=gl.getAttribLocation(program,'pos');
  gl.enableVertexAttribArray(position);
  gl.vertexAttribPointer(position,2,gl.FLOAT,false,0,0);
  uniform=Object.fromEntries(['resolution','pointer','time','audio'].map(key=>[key,gl.getUniformLocation(program,key)]));
}

if (scene === 'prism') setupPrism();
function frame(stamp) {
  requestAnimationFrame(frame);
  const s = window.liveDesk || { ...pointer, audio:0, fps:60, quality:1, speed:1, paused:false };
  if(s.paused){last=stamp;nextFrame=stamp;return;}
  if(s.fps !== frameLimit){frameLimit=s.fps;nextFrame=stamp;}
  if(s.fps){
    const interval=1000/s.fps;
    if(stamp+0.01<nextFrame) return;
    if(stamp-nextFrame>interval) nextFrame=stamp;
    nextFrame+=interval;
  }
  time+=Math.min((stamp-last)/1000,.1)*s.speed;
  last=stamp;
  const scale=Math.min(devicePixelRatio,2)*s.quality;
  const w=Math.max(1,Math.floor(innerWidth*scale)),h=Math.max(1,Math.floor(innerHeight*scale));
  if(canvas.width!==w||canvas.height!==h){canvas.width=w;canvas.height=h;}
  if(scene==='orbital') orbital(w,h,time,s);
  if(scene==='rain') rain(w,h,time,s);
  if(scene==='spectrum') spectrum(w,h,time,s);
  if(scene==='prism' && gl && uniform){
    gl.viewport(0,0,w,h);
    gl.uniform2f(uniform.resolution,w,h);
    gl.uniform2f(uniform.pointer,s.x,s.y);
    gl.uniform1f(uniform.time,time);
    gl.uniform1f(uniform.audio,s.audio);
    gl.drawArrays(gl.TRIANGLE_STRIP,0,4);
  }
}
requestAnimationFrame(frame);
