import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { RoundedBoxGeometry } from 'three/addons/geometries/RoundedBoxGeometry.js';

const loader = new GLTFLoader();
const stages = new Set();
const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;

/** Bir kartın içindeki 3D sahne: cihaz modeli, ışıklar, döndürme. */
export class DeviceStage {
  constructor(canvas, kind) {
    this.canvas = canvas;
    this.kind = kind;
    this.visible = true;
    this.accent = new THREE.Color('#00e5a0');
    this.pulse = false;
    this.modelUrl = null;

    const r = this.renderer = new THREE.WebGLRenderer({ canvas, antialias: true, alpha: true, powerPreference: 'high-performance' });
    r.setPixelRatio(Math.min(devicePixelRatio, 2));
    r.outputColorSpace = THREE.SRGBColorSpace;
    r.toneMapping = THREE.ACESFilmicToneMapping;
    r.toneMappingExposure = 1.05;

    this.scene = new THREE.Scene();
    const pmrem = new THREE.PMREMGenerator(r);
    this.scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
    pmrem.dispose();

    this.camera = new THREE.PerspectiveCamera(32, 1, 0.05, 100);
    this.camera.position.set(0, 1.35, 4.6);

    const key = new THREE.DirectionalLight(0xffffff, 1.6);
    key.position.set(3, 5, 4);
    this.rim = new THREE.PointLight(this.accent, 18, 12, 1.6);
    this.rim.position.set(-2.4, 1.2, -2.6);
    this.under = new THREE.PointLight(this.accent, 6, 6, 2);
    this.under.position.set(0, -1.4, 0.6);
    this.scene.add(key, this.rim, this.under);

    this.pivot = new THREE.Group();
    this.scene.add(this.pivot);

    const c = this.controls = new OrbitControls(this.camera, canvas);
    c.enableZoom = false;
    c.enablePan = false;
    c.enableDamping = true;
    c.dampingFactor = 0.08;
    c.autoRotate = !reduceMotion;
    c.autoRotateSpeed = 1.6;
    c.minPolarAngle = Math.PI * 0.18;
    c.maxPolarAngle = Math.PI * 0.62;
    c.target.set(0, 0, 0);

    this.setObject(buildPlaceholder(kind));

    this.ro = new ResizeObserver(() => this.resize());
    this.ro.observe(canvas);
    this.io = new IntersectionObserver(([e]) => (this.visible = e.isIntersecting));
    this.io.observe(canvas);
    stages.add(this);
    this.resize();
  }

  resize() {
    const w = this.canvas.clientWidth, h = this.canvas.clientHeight;
    if (!w || !h) return;
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
  }

  setAccent(hex, { pulse = false, active = true } = {}) {
    this.accent.set(hex);
    this.rim.color.copy(this.accent);
    this.under.color.copy(this.accent);
    this.pulse = pulse;
    this.controls.autoRotate = active && !reduceMotion;
    this.applyAccent();
  }

  applyAccent() {
    this.object?.traverse((o) => {
      if (o.userData.accent) { o.material.emissive.copy(this.accent); o.material.emissiveIntensity = 1.6; }
    });
  }

  /** model: URL (string) ya da null. transform: {rotateX,rotateY,rotateZ,scale} derece cinsinden. */
  async setModel(url, transform, onState) {
    if (url === this.modelUrl) return;
    this.modelUrl = url;
    if (!url) { this.setObject(buildPlaceholder(this.kind)); onState?.('placeholder'); return; }
    onState?.('loading');
    try {
      const gltf = await loader.loadAsync(url);
      if (this.modelUrl !== url) return; // bu arada değişti
      this.setObject(normalize(gltf.scene, transform));
      onState?.('model');
    } catch (err) {
      console.error('Model yüklenemedi', url, err);
      this.modelUrl = null;
      this.setObject(buildPlaceholder(this.kind));
      onState?.('error');
    }
  }

  setObject(obj) {
    if (this.object) {
      this.pivot.remove(this.object);
      this.object.traverse((o) => {
        o.geometry?.dispose();
        [].concat(o.material || []).forEach((m) => m.dispose());
      });
    }
    this.object = obj;
    this.pivot.add(obj);
    this.applyAccent();
  }

  frame(t) {
    if (!this.visible) return;
    this.controls.update();
    // ince süzülme + şarjda/kritikte ışık nabzı
    this.pivot.position.y = reduceMotion ? 0 : Math.sin(t * 1.2) * 0.04;
    const k = this.pulse ? 0.65 + 0.35 * Math.sin(t * 3.2) : 1;
    this.rim.intensity = 18 * k;
    this.under.intensity = 6 * k;
    this.renderer.render(this.scene, this.camera);
  }

  dispose() {
    stages.delete(this);
    this.ro.disconnect();
    this.io.disconnect();
    this.controls.dispose();
    this.setObject(new THREE.Group());
    this.renderer.dispose();
  }
}

// Tüm sahneler için tek animasyon döngüsü. Pencere gizliyken tarayıcı rAF'ı zaten durdurur.
const clock = new THREE.Clock();
(function loop() {
  requestAnimationFrame(loop);
  const t = clock.getElapsedTime();
  for (const s of stages) s.frame(t);
})();

// ---------- model hazırlama ----------

const DEG = Math.PI / 180;

function normalize(root, transform) {
  const tr = Object.assign({ rotateX: 0, rotateY: 0, rotateZ: 0, scale: 1 }, transform || {});
  const holder = new THREE.Group();
  root.rotation.set(tr.rotateX * DEG, tr.rotateY * DEG, tr.rotateZ * DEG);
  holder.add(root);
  holder.updateMatrixWorld(true);

  const box = new THREE.Box3().setFromObject(holder);
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const s = (2.0 / Math.max(size.x, size.y, size.z || 1)) * tr.scale;
  root.position.sub(center); // holder başlangıçta olduğu için bu, modeli orijine ortalar
  const wrap = new THREE.Group();
  wrap.add(holder);
  wrap.scale.setScalar(s);

  root.traverse((o) => {
    if (o.isMesh) {
      o.castShadow = o.receiveShadow = false;
      [].concat(o.material || []).forEach((m) => { if (m.envMapIntensity !== undefined) m.envMapIntensity = 1.1; });
    }
  });
  return wrap;
}

// ---------- model gelene kadar yer tutucu şekiller ----------

function mat(color, opts = {}) {
  // Koyu, mat plastik: ortam yansımasını kıs ki gümüş gibi görünmesin.
  return new THREE.MeshPhysicalMaterial({ color, roughness: 0.55, metalness: 0, clearcoat: 0.15, clearcoatRoughness: 0.6, envMapIntensity: 0.35, ...opts });
}

function buildPlaceholder(kind) {
  const g = new THREE.Group();
  const body = mat('#1c1f26');
  const soft = mat('#2a2e37', { roughness: 0.8, clearcoat: 0 });
  const accent = new THREE.MeshStandardMaterial({ color: '#ffffff', emissive: '#00e5a0', emissiveIntensity: 0.0, roughness: 0.3 });

  if (kind === 'mouse') {
    const shell = new THREE.Mesh(new THREE.SphereGeometry(1, 64, 48), body);
    shell.scale.set(0.62, 0.36, 1.05);
    const base = new THREE.Mesh(new THREE.CylinderGeometry(0.6, 0.6, 0.08, 48), soft);
    base.scale.set(1, 1, 1.72);
    base.position.y = -0.02;
    const wheel = new THREE.Mesh(new THREE.CylinderGeometry(0.075, 0.075, 0.06, 32), soft);
    wheel.rotation.z = Math.PI / 2;
    wheel.position.set(0, 0.31, -0.45);
    const led = new THREE.Mesh(new THREE.TorusGeometry(0.6, 0.012, 8, 96), accent);
    led.rotation.x = Math.PI / 2;
    led.scale.set(1, 1.74, 1);
    led.position.y = 0.025;
    g.add(shell, base, wheel, led);
    g.position.y = -0.12;
    g.scale.setScalar(1.2);
  } else if (kind === 'headset') {
    const band = new THREE.Mesh(new THREE.TorusGeometry(0.95, 0.07, 20, 96, Math.PI), body);
    band.position.y = 0.15;
    const pad = new THREE.Mesh(new THREE.TorusGeometry(0.88, 0.05, 16, 64, Math.PI * 0.55), soft);
    pad.rotation.z = Math.PI * 0.225;
    pad.position.y = 0.15;
    g.add(band, pad);
    for (const sx of [-1, 1]) {
      const cup = new THREE.Mesh(new THREE.CylinderGeometry(0.42, 0.42, 0.24, 48), body);
      cup.rotation.z = Math.PI / 2;
      cup.position.set(sx * 0.98, -0.3, 0);
      cup.scale.set(1, 1, 1.2);
      const cushion = new THREE.Mesh(new THREE.TorusGeometry(0.3, 0.1, 18, 48), soft);
      cushion.rotation.y = Math.PI / 2;
      cushion.position.set(sx * 0.83, -0.3, 0);
      cushion.scale.set(1, 1.2, 1);
      const logo = new THREE.Mesh(new THREE.CircleGeometry(0.12, 32), accent);
      logo.rotation.y = sx * Math.PI / 2;
      logo.position.set(sx * 1.105, -0.3, 0);
      g.add(cup, cushion, logo);
    }
    g.scale.setScalar(0.82);
    g.position.y = 0.05;
  } else if (kind === 'controller') {
    const shell = new THREE.Mesh(new RoundedBoxGeometry(2.1, 0.36, 1.0, 6, 0.17), body);
    g.add(shell);
    for (const sx of [-1, 1]) {
      const grip = new THREE.Mesh(new THREE.CapsuleGeometry(0.3, 0.55, 8, 24), body);
      grip.rotation.x = Math.PI / 2 - 0.35;
      grip.rotation.z = sx * 0.35;
      grip.position.set(sx * 0.78, -0.1, 0.55);
      const stick = new THREE.Mesh(new THREE.CylinderGeometry(0.15, 0.13, 0.12, 32), soft);
      stick.position.set(sx * 0.38, 0.24, 0.22);
      g.add(grip, stick);
    }
    const pad = new THREE.Mesh(new RoundedBoxGeometry(0.75, 0.04, 0.42, 4, 0.03), soft);
    pad.position.set(0, 0.19, -0.18);
    const bar = new THREE.Mesh(new RoundedBoxGeometry(0.6, 0.05, 0.05, 2, 0.02), accent);
    bar.position.set(0, 0.12, -0.52);
    bar.userData.lightbar = true;
    g.add(pad, bar);
    g.position.y = 0.05;
    g.rotation.x = 0.15;
  } else {
    g.add(new THREE.Mesh(new RoundedBoxGeometry(1.3, 0.8, 0.5, 6, 0.12), body));
  }

  g.userData.placeholder = true;
  g.traverse((o) => { if (o.material === accent) o.userData.accent = true; });
  return g;
}
