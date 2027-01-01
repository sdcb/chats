import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, '.', 'CHATS_DEV_')
  const target = 'http://127.0.0.1:' + (env.CHATS_DEV_API_PORT || '5000')
  return {
    plugins: [react()],
    server: {
      port: Number(env.CHATS_DEV_PORT || 5173),
      strictPort: true,
      proxy: {
        '/api': target,
        '/v1': { target, ws: true },
        '/health': target,
      },
    },
  }
})
