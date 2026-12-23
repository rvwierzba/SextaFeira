import React, { useEffect, useRef } from 'react';
import * as THREE from 'three';
import { isApp } from '../../lib/core';
import { countFrame } from '../../lib/frames';

export type AgentVisualState = 'IDLE' | 'LISTENING' | 'THINKING' | 'SPEAKING' | 'EXECUTING';

interface HologramCoreCanvasProps {
  state: AgentVisualState;
  level: { readonly current: number }; // 0 a 1, do microfone ou da fala. Lido a cada quadro, sem redesenhar a tela
}

export const HologramCoreCanvas: React.FC<HologramCoreCanvasProps> = ({ state, level }) => {
  const containerRef = useRef<HTMLDivElement>(null);
  const stateRef = useRef(state);

  useEffect(() => {
    stateRef.current = state;
  }, [state]);

  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;

    const width = container.clientWidth;
    const height = container.clientHeight;

    // Scene, Camera, Renderer
    const scene = new THREE.Scene();
    const camera = new THREE.PerspectiveCamera(45, width / height, 0.1, 1000);

    const renderer = new THREE.WebGLRenderer({ antialias: !isApp, alpha: true, powerPreference: isApp ? 'low-power' : 'high-performance' });
    renderer.setSize(width, height);
    renderer.setPixelRatio(Math.min(window.devicePixelRatio, isApp ? 1.5 : 2));
    container.appendChild(renderer.domElement);

    // 1. Fibonacci Sphere Lattice of Delicate White Points (Matheus Tilli JARVIS Aesthetic)
    const numPoints = 1600;
    const baseRadius = 1.65;
    const positions = new Float32Array(numPoints * 3);
    const angles = new Float32Array(numPoints * 2);
    const goldenRatio = (1 + Math.sqrt(5)) / 2;

    for (let i = 0; i < numPoints; i++) {
      // Golden Spiral / Fibonacci sphere distribution
      const theta = (2 * Math.PI * i / goldenRatio) % (2 * Math.PI);
      const phi = Math.acos(1 - 2 * (i + 0.5) / numPoints);
      positions.set([baseRadius * Math.sin(phi) * Math.cos(theta), baseRadius * Math.sin(phi) * Math.sin(theta), baseRadius * Math.cos(phi)], i * 3);
      angles.set([theta, phi], i * 2);
    }

    const geometry = new THREE.BufferGeometry();
    geometry.setAttribute('position', new THREE.BufferAttribute(positions, 3));
    geometry.setAttribute('angles', new THREE.BufferAttribute(angles, 2));

    // Create crisp round circular texture for points
    const canvas = document.createElement('canvas');
    canvas.width = 64;
    canvas.height = 64;
    const ctx = canvas.getContext('2d');
    if (ctx) {
      const gradient = ctx.createRadialGradient(32, 32, 0, 32, 32, 30);
      gradient.addColorStop(0, 'rgba(255, 255, 255, 1)');
      gradient.addColorStop(0.3, 'rgba(240, 250, 255, 0.9)');
      gradient.addColorStop(0.65, 'rgba(0, 240, 255, 0.45)');
      gradient.addColorStop(1, 'rgba(0, 240, 255, 0)');
      ctx.fillStyle = gradient;
      ctx.fillRect(0, 0, 64, 64);
    }
    const pointTexture = new THREE.CanvasTexture(canvas);

    // Delicate points material - White with subtle electric cyan aura
    const material = new THREE.PointsMaterial({
      color: 0xffffff,
      size: 0.042,
      map: pointTexture,
      transparent: true,
      opacity: 0.92,
      blending: THREE.AdditiveBlending,
      depthWrite: false
    });
    // A onda é calculada pela placa de vídeo: o processador fica livre para o modelo, e a esfera não disputa com ele.
    const motion = { uSize: { value: 0.015 }, uTurn: { value: 0 }, uRise: { value: 0 } };
    material.onBeforeCompile = shader => {
      Object.assign(shader.uniforms, motion);
      shader.vertexShader = 'attribute vec2 angles;\nuniform float uSize, uTurn, uRise;\n' + shader.vertexShader.replace('#include <begin_vertex>',
        'vec3 transformed = position * (1.0 + sin(angles.x * 4.0 + uTurn) * cos(angles.y * 3.0 - uRise) * uSize);');
    };

    const pointCloud = new THREE.Points(geometry, material);
    scene.add(pointCloud);

    // Subtle soft inner ambient core glow
    const innerGlowGeo = new THREE.SphereGeometry(1.2, 32, 32);
    const innerGlowMat = new THREE.MeshBasicMaterial({
      color: 0x004488,
      transparent: true,
      opacity: 0.08,
      blending: THREE.AdditiveBlending
    });
    const innerGlow = new THREE.Mesh(innerGlowGeo, innerGlowMat);
    scene.add(innerGlow);

    // Em tela estreita (celular em pé), a câmera se afasta até a esfera caber inteira.
    const frame = () => {
      camera.position.z = Math.max(5.2, 4.7 / camera.aspect);
      material.size = 0.042 * camera.position.z / 5.2;
    };
    frame();

    // Resize Handler
    const handleResize = () => {
      if (!container) return;
      const w = container.clientWidth;
      const h = container.clientHeight;
      camera.aspect = w / h;
      frame();
      camera.updateProjectionMatrix();
      renderer.setSize(w, h);
    };
    window.addEventListener('resize', handleResize);

    // Gentle mouse parallax
    let mouseX = 0;
    let mouseY = 0;
    const handleMouseMove = (e: MouseEvent) => {
      mouseX = (e.clientX / window.innerWidth - 0.5) * 0.4;
      mouseY = (e.clientY / window.innerHeight - 0.5) * 0.4;
    };
    window.addEventListener('mousemove', handleMouseMove);

    // ── Animação ──
    // Ritmo, tamanho da onda e cor vão aos poucos de um estado para o outro. Trocar de uma vez dava um tranco.
    const now = { wave: 0.015, pace: 1.5, spin: 0.08, audio: 0, color: new THREE.Color(0xf0faff) };
    const goal = new THREE.Color();
    let animationFrameId = 0;
    let last = performance.now();
    let time = 0;
    let slow = 0;

    const animate = (at: number) => {
      animationFrameId = requestAnimationFrame(animate);
      const passed = (at - last) / 1000;
      if (isApp && passed < 0.0105) return; // telas de 120 Hz: a metade já é fluida e gasta menos bateria
      last = at;
      const currentState = stateRef.current;
      countFrame(currentState, passed);
      const dt = Math.min(Math.max(passed, 0), 0.05); // depois de uma parada, continua de onde estava em vez de saltar
      time += dt;

      // Celular sem folga: diminui a resolução da esfera, nunca a fluidez.
      if (isApp && passed < 0.5) {
        slow = slow * 0.97 + passed * 0.03;
        if (slow > 0.021 && time > 3 && renderer.getPixelRatio() > 1) { renderer.setPixelRatio(renderer.getPixelRatio() - 0.25); slow = 0; }
      }

      const busy = currentState === 'THINKING' || currentState === 'EXECUTING';
      const heard = currentState === 'LISTENING' || currentState === 'SPEAKING' ? level.current : 0;
      const ease = 1 - Math.exp(-dt * 5);
      now.audio += (heard - now.audio) * (1 - Math.exp(-dt * 14));
      const [spin, wave, pace, color] = busy ? [0.25, 0.06, 5, 0xffea9f]
        : currentState === 'LISTENING' ? [0.12, 0.03, 3.5, 0xe8fcff]
        : currentState === 'SPEAKING' ? [0.14, 0.04, 4, 0xffffff] : [0.08, 0.015, 1.5, 0xf0faff];
      now.spin += (spin - now.spin) * ease;
      now.wave += (wave + (busy ? Math.sin(time * 6) * 0.03 : 0) - now.wave) * ease;
      now.pace += (pace - now.pace) * ease;
      now.color.lerp(goal.setHex(color), ease);
      material.color.copy(now.color);

      motion.uSize.value = now.wave + now.audio * 0.42;
      motion.uTurn.value = (motion.uTurn.value + now.pace * dt) % (Math.PI * 2);
      motion.uRise.value = (motion.uRise.value + now.pace * 0.8 * dt) % (Math.PI * 2);
      pointCloud.rotation.y += now.spin * dt;
      pointCloud.rotation.x = Math.sin(time * 0.2) * 0.08;

      const follow = 1 - Math.exp(-dt * 3);
      camera.position.x = THREE.MathUtils.lerp(camera.position.x, mouseX, follow);
      camera.position.y = THREE.MathUtils.lerp(camera.position.y, -mouseY, follow);
      camera.lookAt(0, 0, 0);

      renderer.render(scene, camera);
    };
    animationFrameId = requestAnimationFrame(animate);

    return () => {
      cancelAnimationFrame(animationFrameId);
      window.removeEventListener('resize', handleResize);
      window.removeEventListener('mousemove', handleMouseMove);
      renderer.dispose();
      geometry.dispose();
      material.dispose();
      pointTexture.dispose();
      innerGlowGeo.dispose();
      innerGlowMat.dispose();
      if (container.contains(renderer.domElement)) {
        container.removeChild(renderer.domElement);
      }
    };
  }, []);

  return (
    <div
      ref={containerRef}
      style={{
        position: 'absolute',
        top: 0,
        left: 0,
        width: '100%',
        height: '100%',
        zIndex: 2,
        pointerEvents: 'none'
      }}
    />
  );
};
