# MiniMax M4 及其他模型「无法读图」修复记录

日期：2026-12-05
Profile：`C:\Users\kangq\.dsh\profiles\desktop`（DSH Desktop 0.2.2-rc.5）

## 一、根因

`@deepseek-ai/dsh-llm-pi-ai` 在解析每个模型时，按下面顺序决定它的输入模态
（`src/catalog.ts`，`resolveRouteModels`）：

```
declaredInput(entry.input)          // 模型条目里显式写的 input
  ?? base?.input                    // pi-ai 安装目录里该模型的能力
  ?? [...provider.defaultInput]     // provider 级兜底，默认 ['text']
```

`src/config.ts` 里 `defaultInput` 的默认值是 `['text']`（`DEFAULT_INPUT`）。

发请求时 `src/adapter.ts` 有一道硬校验：

```ts
const containsImage = options.messages.some(m => contentHasImage(m.content))
if (containsImage && !model.input.includes('image')) {
  throw new LlmError(`pi-ai model "${model.id}" does not support image input`, 'UNSUPPORTED_CONTENT')
}
```

而 `cordis.patch.yml` 里这些模型**都没写 `input`**，两个 provider 也没写 `defaultInput`，
于是它们全被当成纯文本模型 → 一附图就抛 `UNSUPPORTED_CONTENT`：

| provider | 缺 `input` 的模型 |
|---|---|
| `w`（WorkBuddy 网关） | `glm-5.3-flash`、`minimax-m4` |
| `workg`（guo） | `deepseek-v4.1-flash`、`glm-5.3-flash`、`kimi-k3.1-pro`、`minimax-m4` |

网关侧其实一直是支持视觉的（实测 `POST http://127.0.0.1:8788/v1/chat/completions`
带 `image_url`：minimax-m4 / deepseek-v4.1-flash / glm-5.3-flash / kimi-k3.1-pro 都正确答出「Red」），
问题只在 DSH 这一侧的模态声明。

## 二、改动

文件：`C:\Users\kangq\.dsh\profiles\desktop\cordis.patch.yml`
备份：同目录 `cordis.patch.yml.bak-before-vision-unlock-20261205-233400`

1. 两个 provider 各加一层兜底，以后新增的模型默认就带 image：

```yaml
      w:
        ...
        defaultInput:
          - text
          - image
      workg:
        ...
        defaultInput:
          - text
          - image
```

2. 上面 6 个模型逐条补 `input`（与其它已能读图的模型写法一致）：

```yaml
          - id: minimax-m4
            name: MiniMax-M4
            contextWindow: 1000000
            maxTokens: 128000
            input:
              - text
              - image
```

改完后 `desktop` profile 下 **29 个模型全部解析出 `inputModalities: [text, image]`**。

## 三、验证

1. **Schema 校验**：用 `@deepseek-ai/dsh-llm-pi-ai` 导出的 `Config` schema 跑一遍改后的
   providers，29/29 通过、0 个缺 image（`vision-check.mjs`）。
2. **热重载生效**：`cordis.patch.yml` 在长驻界面里是热重载的（`dsh-app-boot` 的
   `app-boot/config-reload`），改完无需重启；用 `read_image` 读一张 128×128 纯红 PNG，
   当前会话模型（workg/deepseek-v4.1-flash）正常收到图像并识别为红色 —— 改动前这条路径会抛
   `UNSUPPORTED_CONTENT`。
3. **幂等**：`node fix-vision-inputs.mjs <patch> --dry-run` 输出「无需修改」。

## 四、回滚

```powershell
Copy-Item "$env:USERPROFILE\.dsh\profiles\desktop\cordis.patch.yml.bak-before-vision-unlock-20261205-233400" `
          "$env:USERPROFILE\.dsh\profiles\desktop\cordis.patch.yml" -Force
```

## 五、已知的、与本次修复无关的问题

- `minimax-m3.1-flash` 在网关上**纯文本请求也返回 400**（`{"model":"minimax-m3.1-flash","messages":[{"role":"user","content":"say hi"}]}`），
  是网关侧该模型路由不可用，不是模态问题。
- `w` provider 里 `hy4-preview` 的 id 与网关 `/v1/models` 列出的 `hy4-preview-f` 不一致，
  选这个模型会 404 —— 属于另一件事。

## 六、其它机器 / 手机端

`cordis.patch.yml` 是 per-profile 的，手机端 DSH Go 有自己的 profile。
把那边的 `cordis.patch.yml` 拉出来跑一遍即可：

```powershell
node fix-vision-inputs.mjs <手机上的 cordis.patch.yml> --dry-run   # 先看要改什么
node fix-vision-inputs.mjs <手机上的 cordis.patch.yml>             # 落盘（会自动备份）
```

注意：该脚本会整体重写 YAML，**会丢掉文件里的注释**；想保留注释就按 `--dry-run` 的清单手工编辑。
