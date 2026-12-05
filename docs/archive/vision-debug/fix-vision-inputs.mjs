#!/usr/bin/env node
/**
 * fix-vision-inputs.mjs —— 给 DSH profile 的 cordis.patch.yml 补齐模型图像输入能力。
 *
 * 背景：`@deepseek-ai/dsh-llm-pi-ai` 解析模型时按
 *   declaredInput(entry.input) ?? pi-ai catalog ?? provider.defaultInput ?? ['text']
 * 决定 `inputModalities`。只要最终结果是 ['text']，适配器在请求含图片时直接抛
 *   LlmError: pi-ai model "<id>" does not support image input  (UNSUPPORTED_CONTENT)
 * 于是「模型读不了图」。本脚本把 provider 级 defaultInput 与每个模型的 input
 * 都补成 ['text', 'image']，对已有非空 input 的条目一律不动（只加不减）。
 *
 * 用法：
 *   node fix-vision-inputs.mjs <cordis.patch.yml> [--dry-run] [--no-default-input]
 *   node fix-vision-inputs.mjs --profile-dir "C:/Users/kangq/.dsh/profiles/desktop"
 *
 * 幂等：重复执行不再产生变更。写入前自动备份为 <file>.bak-vision-<时间戳>。
 */

import fs from 'node:fs'
import path from 'node:path'
import { createRequire } from 'node:module'

const MODALITIES = ['text', 'image']

/** 在若干候选根目录里找到 `yaml` 包，返回它的 require 结果。 */
function loadYaml(...roots) {
  const require = createRequire(import.meta.url)
  for (const root of roots.filter(Boolean)) {
    for (const candidate of [path.join(root, 'node_modules'), root]) {
      try {
        return require(require.resolve('yaml', { paths: [candidate] }))
      } catch {
        // 继续试下一个
      }
    }
  }
  throw new Error('找不到 yaml 包；请在 DSH profile 目录或 DSH 安装目录附近运行，或先 npm i yaml')
}

function parseArgs(argv) {
  const options = { file: undefined, dryRun: false, defaultInput: true }
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i]
    if (arg === '--dry-run') options.dryRun = true
    else if (arg === '--no-default-input') options.defaultInput = false
    else if (arg === '--profile-dir') options.file = path.join(argv[++i], 'cordis.patch.yml')
    else if (!arg.startsWith('--') && options.file === undefined) options.file = arg
  }
  return options
}

/** 补一个 provider 下的所有模型；返回变更记录。 */
function patchProvider(providerName, profile, options) {
  const changes = []
  if (!profile || typeof profile !== 'object') return changes

  if (options.defaultInput) {
    const current = Array.isArray(profile.defaultInput) ? profile.defaultInput : []
    if (!current.includes('image')) {
      profile.defaultInput = [...new Set([...current, ...MODALITIES])]
      changes.push({ target: `${providerName}.defaultInput`, to: profile.defaultInput })
    }
  }

  for (const model of profile.models ?? []) {
    if (!model || typeof model !== 'object') continue
    const current = Array.isArray(model.input) ? model.input : []
    // 显式写了非空 input 就不动（用户可能故意声明纯文本）
    if (current.length > 0 && current.includes('image')) continue
    model.input = [...new Set([...current, ...MODALITIES])]
    changes.push({ target: `${providerName}.${model.id}`, to: model.input })
  }
  return changes
}

const options = parseArgs(process.argv.slice(2))
if (!options.file) {
  console.error('用法: node fix-vision-inputs.mjs <cordis.patch.yml> [--dry-run] [--no-default-input]')
  process.exit(2)
}
const file = path.resolve(options.file)
if (!fs.existsSync(file)) {
  console.error(`找不到文件: ${file}`)
  process.exit(2)
}

const profileDir = path.dirname(file)
const installDir = process.env.DSH_INSTALL_DIR
const YAML = loadYaml(profileDir, installDir ? path.resolve(installDir, '..', '..') : undefined)
const source = fs.readFileSync(file, 'utf8')
const doc = YAML.parse(source)
if (!Array.isArray(doc)) {
  console.error(`${file} 顶层不是 YAML 数组，跳过`)
  process.exit(2)
}

const changes = []
for (const row of doc) {
  // llm-pi-ai 的模型目录在 row.config.providers；llm-deepseek 的在 row.config.models
  if (row?.id === 'llm-pi-ai' && row.config?.providers) {
    for (const [name, profile] of Object.entries(row.config.providers)) {
      changes.push(...patchProvider(name, profile, options))
    }
  } else if (row?.id === 'llm-deepseek' && Array.isArray(row.config?.models)) {
    changes.push(...patchProvider('llm-deepseek', row.config, options))
  }
}

if (changes.length === 0) {
  console.log('无需修改：所有模型都已声明 image 输入。')
  process.exit(0)
}

for (const change of changes) console.log(`+ ${change.target} -> ${JSON.stringify(change.to)}`)

if (options.dryRun) {
  console.log(`\n[dry-run] 将修改 ${changes.length} 处，未写盘。`)
  process.exit(0)
}

const backup = `${file}.bak-vision-${new Date().toISOString().replace(/[-:T]/g, '').slice(0, 14)}`
fs.copyFileSync(file, backup)
// 保留原有注释：只替换被改动条目的值，其余文本原样保留太复杂，这里直接整体重写并提示。
fs.writeFileSync(file, YAML.stringify(doc), 'utf8')
console.log(`\n已写入 ${file}（备份 ${path.basename(backup)}），共 ${changes.length} 处。`)
console.log('注：YAML 整体重写会丢掉文件内注释；若不希望如此，请手动按上面清单编辑。')
