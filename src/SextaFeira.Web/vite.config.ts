import { copyFileSync, mkdirSync } from 'node:fs';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// O detector de voz roda no navegador e carrega estes arquivos por URL. Servidos por nós: funciona sem internet.
const VAD_ASSETS = [
  'node_modules/@ricky0123/vad-web/dist/silero_vad_v5.onnx',
  'node_modules/@ricky0123/vad-web/dist/vad.worklet.bundle.min.js',
  'node_modules/onnxruntime-web/dist/ort-wasm-simd-threaded.mjs',
  'node_modules/onnxruntime-web/dist/ort-wasm-simd-threaded.wasm',
];
mkdirSync('public/vad', { recursive: true });
for (const file of VAD_ASSETS) copyFileSync(file, `public/vad/${file.split('/').pop()}`);

// Em produção o HUD é servido pelo próprio backend (wwwroot), então tudo usa caminhos relativos.
// Em desenvolvimento (npm run dev) as chamadas /api e /hubs vão para o backend em localhost:5000.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../SextaFeira.WebApi/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 1500,
  },
  server: {
    port: 5173, // só neste computador: o servidor de desenvolvimento não deve ficar exposto na rede
    proxy: {
      '/api': 'http://localhost:5000',
      '/hubs': { target: 'http://localhost:5000', ws: true },
    },
  },
});
