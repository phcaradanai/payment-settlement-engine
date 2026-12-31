import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

export default defineConfig({
  plugins: [react()],
  // PSE_API points the development server at another copy of the system, so that trying things out leaves your own data alone.
  server: { port: 5173, proxy: { '/v1': process.env.PSE_API ?? 'http://127.0.0.1:18080' } },
  // The API's content security policy allows no inline scripts and no data: fonts.
  // The one large file is the town (three.js). It loads after the page is ready for work, which never waits for it.
  build: { assetsInlineLimit: 0, modulePreload: { polyfill: false }, chunkSizeWarningLimit: 700 },
});
