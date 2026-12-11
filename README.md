# FFXIV Dalamud 插件 · 主分发仓库

本仓库只做一件事：托管 **pluginmaster.json**，为我的卫月（Dalamud）插件提供一个统一的自定义仓库地址。

## 使用方式

1. 游戏内 `/xlplugins`
2. 设置 → **插件** → **第三方插件**
3. 在第三方插件仓库里粘贴本仓库 `pluginmaster.json` 的 raw 地址：
   `https://raw.githubusercontent.com/imztm123/ZTMminitools/main/pluginmaster.json`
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

## 新增一个插件

1. 在该插件项目里维护 `build.ps1` / `release.ps1`（本仓库只存索引）；
2. 发布时运行 `release.ps1 -Version x.y.z -Owner <用户> -Repo <插件仓库> -DistributionRepo <本仓库路径>`；
3. 脚本会按 `InternalName` 合并条目：已存在则原地替换，不存在则追加，其他插件条目原样保留；
4. 提交前有安全断言：`git status --porcelain` 只允许 `pluginmaster.json` 变更。

## 标签命名约定

同一 GitHub 仓库下 tag 全局唯一，因此各插件 Release 标签统一加前缀：

```
minerhelper-v1.0.3
vnavmesh-v1.2.3.16
```

下载链接随之形如：

```
https://github.com/<用户>/<插件仓库>/releases/download/minerhelper-v1.0.3/MinerHelper_v1.0.3.zip
```
