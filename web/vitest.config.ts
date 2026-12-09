import { fileURLToPath } from 'node:url'
import { availableParallelism } from 'node:os'
import { mergeConfig, defineConfig, configDefaults } from 'vitest/config'
import viteConfig from './vite.config.ts'

export default mergeConfig(
  viteConfig,
  defineConfig({
    test: {
      environment: 'jsdom',
      // Browser storage belongs to jsdom; Node's host webstorage can otherwise shadow it.
      execArgv: ['--no-experimental-webstorage'],
      // Bound module-transform contention on workstation hosts that also run installed VM QA.
      maxWorkers: Math.min(4, availableParallelism()),
      exclude: [...configDefaults.exclude, 'e2e/**'],
      root: fileURLToPath(new URL('./', import.meta.url)),
    },
  }),
)
