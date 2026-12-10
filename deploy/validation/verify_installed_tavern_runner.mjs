import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'

const file = process.argv[2]
if (!file) throw new Error('Provide the generated installed Tavern browser runner.')
const root = fileURLToPath(new URL('../../', import.meta.url))
const config = fileURLToPath(new URL('./installed_tavern_runner.oxlintrc.json', import.meta.url))
try {
  execFileSync(process.execPath, ['--check', resolve(file)], { stdio: 'inherit' })
  execFileSync(resolve(root, 'web/node_modules/.bin/oxlint'), [
    '--config', config, '--deny', 'no-undef', '--no-ignore', resolve(file),
  ], { cwd: root, stdio: 'inherit' })
} catch (error) {
  process.exitCode = Number.isInteger(error.status) && error.status > 0 ? error.status : 1
}
