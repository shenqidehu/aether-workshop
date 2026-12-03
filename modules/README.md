# 协议目录

每个子目录是一个协议（模块）。主程序启动时扫描这里，读 `protocol.json` 并加载实现。

**加一个协议不需要改主程序任何一行代码。**

---

## 最小结构

```
modules/my-protocol/
├─ protocol.json
└─ MyProtocol.dll
```

## protocol.json

```jsonc
{
  "id": "my-protocol",
  "name": "我的协议",
  "subtitle": "一句话说明",
  "version": "1.0.0",
  "author": "YG",
  "accent": "#A855F7",
  "order": 100,
  "type": "native",
  "entry": "MyProtocol.dll",
  "view": "MyNamespace.MyProtocolView",

  "requires": {
    "admin": false,
    "minOs": "6.1",
    "dotnet": "6.0",
    "paths": []
  },

  "permissions": ["filesystem", "registry"]
}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` | ✅ | 唯一标识，kebab-case，同时是配置文件名 |
| `name` | ✅ | 显示名 |
| `order` | | 导航排序，小的在前 |
| `type` | ✅ | `native`（C# dll）或 `declarative`（JSON 指令，M2 实现） |
| `entry` | native 必填 | dll 文件名，与本目录同级 |
| `view` | | UserControl 的完整类型名，留空则显示占位页 |
| `accent` | | 主题强调色 |
| `permissions` | | UI 上明示该协议会碰什么 |

## 实现 IProtocol

引用 `Aether.Core.dll` 和 `Aether.Foundation.dll`（从主程序目录拿）。

```csharp
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace MyNamespace
{
    public sealed class MyProtocol : ProtocolBase
    {
        private ProtocolManifest _manifest;

        public override ProtocolManifest Manifest =>
            _manifest ??= Json.LoadFile<ProtocolManifest>(
                System.IO.Path.Combine(AppPaths.Modules, "my-protocol", "protocol.json"));

        // 环境体检：管理员？路径在？依赖软件装了？
        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(ValidateResult.Pass());

        // 生成计划。只对"未应用"的项生成 Action。
        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(
            IContext ctx, CancellationToken ct)
        {
            var list = new List<PlannedAction>
            {
                new PlannedAction
                {
                    Id = "step-1",
                    Type = "fs.ensureDir",
                    Description = "确保目录存在",
                    Args = { ["path"] = "${DATA}\\my-protocol" }
                }
            };
            return Task.FromResult<IReadOnlyList<PlannedAction>>(list);
        }

        // 执行单步
        public override Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            try
            {
                switch (action.Type)
                {
                    case "fs.ensureDir":
                        var p = ctx.Paths.Expand((string)action.Args["path"]);
                        System.IO.Directory.CreateDirectory(p);
                        return Task.FromResult(ActionResult.Success(p));

                    default:
                        return Task.FromResult(ActionResult.Fail("未知动作：" + action.Type));
                }
            }
            catch (Exception ex)
            {
                return Task.FromResult(ActionResult.Fail(ex.Message, ex));
            }
        }

        // 探测当前是否已生效
        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(ProtocolStateResult.Of(ProtocolState.NotApplied));
    }
}
```

## 能拿到的上下文

`IContext` 提供：

| 成员 | 说明 |
|---|---|
| `ctx.Paths.Expand("${DATA}")` | 路径变量展开（见 docs §7.5） |
| `ctx.Config.Get<T>(id)` / `Set` | 本协议的配置，存 `data\config\<id>.json` |
| `ctx.Log.Info/Warn/Error` | 结构化日志，自动进 UI 和文件 |
| `ctx.IsElevated` | 是否管理员 |
| `ctx.Render` | 渲染档位（A/B/C/D）、Tier、DWM 状态 |

## 硬性要求

1. **幂等**：跑 1 次和 100 次结果一致
2. **只写 D 盘**：配置、缓存、产物全部落 `${DATA}`，绝不碰 `%LOCALAPPDATA%`
3. **不引 WPF**：协议层不依赖 UI，才能单测和降级
4. **失败要能解释**：`ActionResult.Fail` 的 message 要写清"为什么"和"下一步怎么办"

## 当前状态

M1 阶段模块加载器已就绪，但还没有任何协议实现。M3–M6 会依次加入：

- `desktop-beautify` 桌面美化
- `oneclick-optimize` 一键优化
- `downloader` 资源下载
- `diagnostics` 诊断中心
