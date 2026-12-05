// 校验 cordis.patch.yml 里 llm-pi-ai 的配置能否通过官方 schema，并打印解析后的模型模态。
import fs from 'node:fs'
import path from 'node:path'
import { createRequire } from 'node:module'

const require = createRequire(import.meta.url)
const profileDir = process.env.PROFILE_DIR
const installDir = process.env.DSH_INSTALL_DIR

const YAML = require(path.join(profileDir, 'node_modules', 'yaml'))
const doc = YAML.parse(fs.readFileSync(path.join(profileDir, 'cordis.patch.yml'), 'utf8'))
const entry = doc.find((row) => row.id === 'llm-pi-ai')
if (!entry) throw new Error('patch 里找不到 llm-pi-ai 条目')

const { pathToFileURL } = await import('node:url')
// DSH_INSTALL_DIR 指向 .../node_modules/@deepseek-ai/dsh，同级包在它的上一级 node_modules 下。
const packagesRoot = path.resolve(installDir, '..', '..')
const target = path.join(packagesRoot, '@deepseek-ai', 'dsh-llm-pi-ai', 'lib', 'index.js')
const mod = await import(pathToFileURL(target).href)
const Config = mod.Config

const parsed = Config({ providers: structuredClone(entry.config.providers) })
let bad = 0
for (const [name, profile] of Object.entries(parsed.providers)) {
  const dflt = profile.defaultInput ?? ['text']
  for (const model of profile.models ?? []) {
    const input = Array.isArray(model.input) && model.input.length > 0 ? model.input : dflt
    const hasImage = input.includes('image')
    if (!hasImage) bad += 1
    console.log(`${name}/${model.id}: input=${JSON.stringify(input)}${hasImage ? '' : '  <-- 仍然无 image'}`)
  }
}
console.log(`\nschema 校验通过；无 image 的模型数 = ${bad}`)
process.exit(bad === 0 ? 0 : 1)
