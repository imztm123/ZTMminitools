# FFXIV Dalamud 插件 · 主分发仓库

本仓库只做一件事：托管 **pluginmaster.json**，为我的卫月（Dalamud）插件提供一个统一的自定义仓库地址。

## 使用方式

1. 游戏内 `/xlplugins`
2. 设置 → **测试版** → **自定义插件仓库**
3. 粘贴本仓库 `pluginmaster.json` 的 raw 地址：
   `https://raw.githubusercontent.com/<你的用户名>/<本仓库名>/main/pluginmaster.json`
4. 点 `+` → 保存 → 回到「所有插件」搜索插件名安装

## 当前收录

| 插件 | InternalName | 说明 |
|---|---|---|
| vnavmesh unstuck CN | `vnavmesh` | vnavmesh 防卡死增强版（两阶段脱困 + 全中文界面） |
| 矿脉探索小助手 | `MinerHelper` | 金碟「矿脉探索」自动完成（需激活码） |

## 说明

- 本仓库**只存放 `pluginmaster.json`**，插件本体（zip）放在各自项目的 Release 中，下载链接指向对应仓库。
- 因此每个插件是独立发版的，本仓库只负责「索引」。
- `.gitignore` 采用白名单模式：只允许 `.gitignore`、`README.md`、`pluginmaster.json` 被跟踪，避免误传构建产物。
- `pluginmaster.json` 由各插件的 `release.ps1` 按 `InternalName` 合并更新，不会覆盖其他插件条目。
