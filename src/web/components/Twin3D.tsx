"use client";
import { useEffect, useRef, useState } from "react";
import type * as THREE_NS from "three";
import type { Twin } from "@/lib/types";
import { stateMeta } from "@/lib/equipment";
import { TONE_HEX, equipmentTone, frameStats, nextPixelRatio, layoutLine, lerpPos, placeTrays, type Layout, type TrayPos } from "@/lib/twin";

export type FrameReport = { fps: number; p95Ms: number; frames: number; pixelRatio: number };

/** WebGL 을 쓸 수 있는지(브라우저 설정·원격 데스크톱·구형 GPU 에서 꺼질 수 있다). 안 되면 2D 로 대체. */
export function webglAvailable(): boolean {
  if (typeof document === "undefined") return false;
  try {
    const c = document.createElement("canvas");
    return !!(c.getContext("webgl2") ?? c.getContext("webgl"));
  } catch {
    return false;
  }
}

type Anim = { from: TrayPos; to: TrayPos; start: number };
type Scene = {
  THREE: typeof THREE_NS;
  scene: THREE_NS.Scene;
  eq: Map<string, { mesh: THREE_NS.Mesh; label: THREE_NS.Sprite; key: string }>;
  trays: Map<string, { mesh: THREE_NS.Mesh; pos: TrayPos; anim?: Anim }>;
  zones: THREE_NS.Object3D[];
  layoutKey: string;
  trayGeo: THREE_NS.BoxGeometry;
  trayMat: THREE_NS.MeshStandardMaterial;
  holdMat: THREE_NS.MeshStandardMaterial;
};

const MOVE_MS = 900;

/** 글자 스프라이트(설비 ID + 상태 아이콘·글자). 색만으로 상태를 전하지 않기 위해 3D 안에도 글자를 둔다. */
function textSprite(THREE: typeof THREE_NS, lines: string[], accent: string) {
  const c = document.createElement("canvas");
  const probe = c.getContext("2d")!;
  probe.font = "bold 34px system-ui, sans-serif";
  const w0 = probe.measureText(lines[0]).width;
  probe.font = "28px system-ui, sans-serif";
  const w1 = lines[1] ? probe.measureText(lines[1]).width : 0;
  c.width = Math.ceil(Math.max(w0, w1) + 36);
  c.height = lines[1] ? 96 : 56;
  const g = c.getContext("2d")!;
  g.fillStyle = "rgba(255,255,255,0.92)";
  g.fillRect(0, 0, c.width, c.height);
  g.fillStyle = accent;
  g.fillRect(0, 0, 10, c.height);
  g.fillStyle = "#191919";
  g.font = "bold 34px system-ui, sans-serif";
  g.fillText(lines[0], 22, 40);
  g.font = "28px system-ui, sans-serif";
  if (lines[1]) g.fillText(lines[1], 22, 80);
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: tex, depthTest: false }));
  s.scale.set((c.width / 96) * 0.6, (c.height / 96) * 0.6, 1);
  s.renderOrder = 10;
  return s;
}

function disposeSprite(s: THREE_NS.Sprite) {
  s.material.map?.dispose();
  s.material.dispose();
}

/**
 * three.js 라인 3D 뷰. 첫 데이터에서 장면을 만들고, 이후 데이터가 바뀌면 설비 색·글자만 바꾸고 트레이는 새 자리로 옮긴다(애니메이션).
 * 매 프레임 간격을 재서 onFrames 로 알린다(60fps 측정 — B-5).
 */
export default function Twin3D({ twin, reducedMotion, onFrames, onError }: {
  twin: Twin; reducedMotion: boolean; onFrames?: (r: FrameReport) => void; onError?: () => void;
}) {
  const host = useRef<HTMLDivElement>(null);
  const sceneRef = useRef<Scene | null>(null);
  const [ready, setReady] = useState(false);
  const twinRef = useRef(twin);
  twinRef.current = twin;
  const motionRef = useRef(reducedMotion);
  motionRef.current = reducedMotion;
  const framesRef = useRef(onFrames);
  framesRef.current = onFrames;

  useEffect(() => {
    let disposed = false;
    let raf = 0;
    let cleanup = () => {};
    void (async () => {
      const THREE = await import("three");
      const { OrbitControls } = await import("three/examples/jsm/controls/OrbitControls.js");
      const el = host.current;
      if (disposed || !el) return;
      let renderer: THREE_NS.WebGLRenderer;
      try {
        renderer = new THREE.WebGLRenderer({ antialias: true });
      } catch {
        onError?.();
        return;
      }
      let ratio = Math.min(window.devicePixelRatio, 2);
      renderer.setPixelRatio(ratio);
      renderer.setSize(el.clientWidth, el.clientHeight);
      renderer.domElement.setAttribute("aria-hidden", "true");
      renderer.domElement.dataset.testid = "twin-canvas";
      el.appendChild(renderer.domElement);

      const scene = new THREE.Scene();
      scene.background = new THREE.Color("#f6f7f9");
      scene.add(new THREE.HemisphereLight(0xffffff, 0x8a8a8a, 2.2));
      const sun = new THREE.DirectionalLight(0xffffff, 1.4);
      sun.position.set(6, 14, 8);
      scene.add(sun);
      const camera = new THREE.PerspectiveCamera(38, el.clientWidth / el.clientHeight, 0.1, 200);
      const controls = new OrbitControls(camera, renderer.domElement);
      controls.enableDamping = true;
      controls.maxPolarAngle = Math.PI * 0.47;

      const floorGeo = new THREE.PlaneGeometry(60, 40);
      const floorMat = new THREE.MeshStandardMaterial({ color: 0xffffff });
      const floor = new THREE.Mesh(floorGeo, floorMat);
      floor.rotation.x = -Math.PI / 2;
      scene.add(floor);
      const grid = new THREE.GridHelper(60, 30, 0xc2c2c2, 0xe7e7e7);
      grid.position.y = 0.002;
      scene.add(grid);

      const s: Scene = {
        THREE, scene, eq: new Map(), trays: new Map(), zones: [], layoutKey: "",
        trayGeo: new THREE.BoxGeometry(0.42, 0.16, 0.42),
        trayMat: new THREE.MeshStandardMaterial({ color: 0x474747 }),
        holdMat: new THREE.MeshStandardMaterial({ color: new THREE.Color(TONE_HEX.warning) }),
      };
      sceneRef.current = s;

      const fit = (layout: Layout) => {
        const { minX, maxX, minZ, maxZ } = layout.bounds;
        const cx = (minX + maxX) / 2;
        const cz = (minZ + maxZ) / 2;
        const span = Math.max(maxX - minX, (maxZ - minZ) * 1.6);
        camera.position.set(cx - span * 0.05, span * 0.72, cz + span * 0.55);
        controls.target.set(cx, 0, cz);
        controls.update();
      };
      (s as Scene & { fit?: (l: Layout) => void }).fit = fit;

      const resize = new ResizeObserver(() => {
        if (!el.clientWidth || !el.clientHeight) return;
        renderer.setSize(el.clientWidth, el.clientHeight);
        camera.aspect = el.clientWidth / el.clientHeight;
        camera.updateProjectionMatrix();
      });
      resize.observe(el);

      // 매 프레임: 트레이 이동 애니메이션 → 렌더 → 프레임 간격 기록(처음 30프레임은 셰이더 준비라 버림)
      let last = 0;
      let skipped = 0;
      let intervals: number[] = [];
      let reportAt = 0;
      const loop = (now: number) => {
        raf = requestAnimationFrame(loop);
        for (const t of s.trays.values()) {
          if (!t.anim) continue;
          const p = lerpPos(t.anim.from, t.anim.to, (now - t.anim.start) / MOVE_MS, motionRef.current);
          t.mesh.position.set(p.x, p.y, p.z);
          if (p === t.anim.to) t.anim = undefined;
        }
        controls.update();
        renderer.render(scene, camera);
        if (last && ++skipped > 30) intervals.push(now - last);
        last = now;
        if (now - reportAt > 1000 && intervals.length >= 10) {
          const st = frameStats(intervals);
          if (st) {
            framesRef.current?.({ ...st, pixelRatio: ratio });
            // 픽셀 수가 병목(GPU 없는 PC 의 소프트웨어 렌더링 실측) → 45fps 아래면 해상도를 한 단계씩 낮춘다(최소 0.75)
            const next = nextPixelRatio(ratio, st.fps);
            if (next !== ratio) {
              ratio = next;
              renderer.setPixelRatio(ratio);
              renderer.setSize(el.clientWidth, el.clientHeight);
            }
          }
          intervals = [];
          reportAt = now;
        }
      };
      raf = requestAnimationFrame(loop);
      setReady(true);

      cleanup = () => {
        cancelAnimationFrame(raf);
        resize.disconnect();
        controls.dispose();
        for (const e of s.eq.values()) {
          e.mesh.geometry.dispose();
          (e.mesh.material as THREE_NS.Material).dispose();
          disposeSprite(e.label);
        }
        for (const z of s.zones) z.traverse((o) => {
          if (o instanceof THREE.Mesh) { o.geometry.dispose(); (o.material as THREE_NS.Material).dispose(); }
          if (o instanceof THREE.Sprite) disposeSprite(o);
        });
        s.trayGeo.dispose();
        s.trayMat.dispose();
        s.holdMat.dispose();
        floorGeo.dispose();
        floorMat.dispose();
        grid.dispose();
        renderer.dispose();
        renderer.domElement.remove();
        sceneRef.current = null;
      };
    })();
    return () => {
      disposed = true;
      cleanup();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // 데이터 → 장면 맞추기
  useEffect(() => {
    const s = sceneRef.current;
    if (!s || !ready) return;
    const { THREE } = s;
    const layout = layoutLine(twin.equipment);
    const layoutKey = [...layout.zones.keys()].join(",");
    if (layoutKey !== s.layoutKey) {
      // 설비 구성이 바뀌면(첫 로드 포함) 구역 바닥·설비 상자를 새로 만든다
      for (const e of s.eq.values()) { s.scene.remove(e.mesh, e.label); e.mesh.geometry.dispose(); (e.mesh.material as THREE_NS.Material).dispose(); disposeSprite(e.label); }
      s.eq.clear();
      for (const z of s.zones) s.scene.remove(z);
      s.zones = [];
      for (const z of layout.zones.values()) {
        if (z.kind !== "zone") continue;
        const g = new THREE.Group();
        const pad = new THREE.Mesh(new THREE.BoxGeometry(z.w, z.h, z.d), new THREE.MeshStandardMaterial({ color: 0xe9ecf1 }));
        pad.position.set(z.x, z.h / 2, z.z);
        const lab = textSprite(THREE, [z.label], "#9c9c9c");
        lab.position.set(z.x, 0.7, z.z + z.d / 2 + 0.2);
        g.add(pad, lab);
        s.scene.add(g);
        s.zones.push(g);
      }
      s.layoutKey = layoutKey;
      (s as Scene & { fit?: (l: Layout) => void }).fit?.(layout);
    }
    for (const e of twin.equipment) {
      const z = layout.zones.get(e.id);
      if (!z) continue;
      const tone = equipmentTone(e);
      const m = stateMeta(e.state);
      const key = `${tone}|${m.label}|${e.communicationStale}`;
      let cur = s.eq.get(e.id);
      if (!cur) {
        const mesh = new THREE.Mesh(new THREE.BoxGeometry(z.w, z.h, z.d), new THREE.MeshStandardMaterial({ color: TONE_HEX[tone], roughness: 0.6 }));
        mesh.position.set(z.x, z.h / 2, z.z);
        const label = textSprite(THREE, [e.id, `${m.icon} ${m.label}`], TONE_HEX[tone]);
        label.position.set(z.x, z.h + 0.75, z.z);
        s.scene.add(mesh, label);
        cur = { mesh, label, key };
        s.eq.set(e.id, cur);
      } else if (cur.key !== key) {
        (cur.mesh.material as THREE_NS.MeshStandardMaterial).color.set(TONE_HEX[tone]);
        s.scene.remove(cur.label);
        disposeSprite(cur.label);
        cur.label = textSprite(THREE, [e.id, `${m.icon} ${e.communicationStale ? "통신 확인" : m.label}`], TONE_HEX[tone]);
        cur.label.position.set(z.x, z.h + 0.75, z.z);
        s.scene.add(cur.label);
        cur.key = key;
      }
    }
    const pos = placeTrays(twin.trays, layout);
    const now = performance.now();
    for (const [id, t] of s.trays) {
      if (!pos.has(id)) { s.scene.remove(t.mesh); s.trays.delete(id); }
    }
    for (const t of twin.trays) {
      const p = pos.get(t.trayId)!;
      const mat = t.onHold > 0 ? s.holdMat : s.trayMat;
      const cur = s.trays.get(t.trayId);
      if (!cur) {
        const mesh = new THREE.Mesh(s.trayGeo, mat);
        mesh.position.set(p.x, p.y, p.z);
        s.scene.add(mesh);
        s.trays.set(t.trayId, { mesh, pos: p });
        continue;
      }
      cur.mesh.material = mat;
      if (cur.pos.x !== p.x || cur.pos.y !== p.y || cur.pos.z !== p.z) {
        const from = { x: cur.mesh.position.x, y: cur.mesh.position.y, z: cur.mesh.position.z, zone: cur.pos.zone };
        cur.anim = { from, to: p, start: now };
        cur.pos = p;
      }
    }
  }, [twin, ready]);

  return <div ref={host} className="twin-3d" data-testid="twin-3d" />;
}
