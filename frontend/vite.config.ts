import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const backend = process.env.CASESNAP_BACKEND ?? 'http://127.0.0.1:5278';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../backend/CaseSnap.Server/wwwroot',
    emptyOutDir: true,
    assetsDir: 'assets',
    sourcemap: false,
    assetsInlineLimit: 0,
  },
  server: {
    host: '127.0.0.1',
    port: 5174,
    strictPort: true,
    proxy: {
      '/api': { target: backend, changeOrigin: true },
      '/health': { target: backend, changeOrigin: true },
      '/pair': { target: backend, changeOrigin: true },
    },
  },
});
