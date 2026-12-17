# StateSync AI Skills

给 AI 编码助手用的 StateSync 技能包，让任意 Agent 装上后能直接安装、设计状态类、接入服务端/客户端和排错，不用手写样板代码。适用于任何支持 `SKILL.md`（Agent Skills）的工具：Claude Code、Codex、Cursor、GitHub Copilot 等。

## 包含的 Skill

| Skill | 作用 |
| --- | --- |
| `statesync` | StateSync 完整知识：安装接入（Unity UPM / 纯 .NET 服务端）、`[StateObject]` / `[Sync(fieldId)]`、`SyncList<T>` / `SyncMap<TKey,TValue>`、`StateRoot` 全量/差量二进制补丁、自动脏标记、源生成器零反射与事件、版本断档全量重发、接入任意传输（WebSocket/TCP/KCP/Fantasy）、性能与排错 |

## 方式一：让 AI 自动安装（推荐）

把下面这句话原样发给任意 AI 助手：

> 按照 https://github.com/flappyzheng/State-Sync/blob/main/Plugins~/statesync/README.md 里的说明，帮我安装 StateSync 的 AI skill。

AI 会自行：拉取 `Plugins~/statesync/skills/statesync/`（`SKILL.md` + `references/`）→ 先问你是装到项目级还是用户级 → 删除同名旧版本 → 复制到对应 skills 目录 → 告诉你安装路径和是否需要重启。装好后不需要手动调用 skill，直接提 StateSync / 状态同步就会自动触发。

## 方式二：手动安装

下载仓库 ZIP（Code → Download ZIP）解压，或 sparse checkout 只拿技能目录：

```bash
git clone --depth 1 --filter=blob:none --sparse https://github.com/flappyzheng/State-Sync.git
cd State-Sync
git sparse-checkout set "Plugins~/statesync/skills"
```

把 `Plugins~/statesync/skills/statesync`（整个文件夹）复制到你的工具 skills 目录：

| 工具 | 项目级 | 用户级（所有项目） |
| --- | --- | --- |
| Claude Code | `<项目>/.claude/skills/` | `~/.claude/skills/` |
| Codex | — | `~/.codex/skills/` |
| Cursor | `<项目>/.cursor/skills/` | 同时读取 `~/.claude/skills/`、`~/.codex/skills/` |
| GitHub Copilot | `<项目>/.github/skills/` | `~/.copilot/skills/` |

安装后目录应为 `skills/statesync/SKILL.md` 和 `skills/statesync/references/*.md`。重启工具生效。

## 更新

重新拉取/下载本仓库 → 删除旧的 `statesync` 文件夹 → 复制新的进去 → 重启工具。

## 装好后怎么用（直接说需求）

- “帮我用 StateSync 做一个玩家大厅状态：金币、卡牌列表、碎片字典，服务端改值客户端自动更新 UI。”
- “把 StateSync 接到我的 Unity 项目 / .NET 服务端里，通过 WebSocket（或 Fantasy 消息）同步补丁。”
- “客户端断线重连后状态对不上，帮我加版本校验和 RequestFull 全量重发。”
- “编译报 STATESYNC002 / STATESYNC004，字段没同步 / 事件没触发，帮我排查。”

## 本仓库里的 StateSync 本体

- 包名 `com.statesync.framework`，命名空间 `StateSync`，UPM 安装：`https://github.com/flappyzheng/State-Sync.git`（可跟 `#v1.0.0` 锁版本）；
- 纯 .NET 服务端引用 `Server~/StateSync.Core.csproj`，源生成器引用 `SourceGenerator~/StateSync.SourceGenerator.csproj`（`OutputItemType="Analyzer"`）；
- 使用文档见仓库根目录 `README.md`。
