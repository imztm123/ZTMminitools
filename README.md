# FFXIV Dalamud 插件 · 主分发仓库

本仓库用于托管 **pluginmaster.json**，为我的卫月（Dalamud）插件提供一个统一的自定义仓库地址，同时托管 MiniToolbox_Combat 和 DeepDungeonHelper 的发布包和图标。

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
| 矿脉探索小助手 | `MinerHelper` | 金碟「矿脉探索」自动完成（需验证码） |
| Mini Toolbox_Combat | `MiniToolbox_Combat` | 一个辅助你打本的工具箱。有各种实用功能！ |
| 深宫引路人 | `DeepDungeonHelper` | 深层迷宫探索、地图与寻宝助手。输入 `/ddh` 打开。 |

## DeepDungeonHelper

- 详细说明：[DeepDungeonHelper/README.md](DeepDungeonHelper/README.md)
- 源码目录：[DeepDungeonHelper/src/](DeepDungeonHelper/src/)
- 协议：[DeepDungeonHelper/LICENSE](DeepDungeonHelper/LICENSE)（GNU GPLv3）
- 当前版本：v1.0.2.6
- 发布包：[DeepDungeonHelper/DeepDungeonHelper-v1.0.2.6.zip](DeepDungeonHelper/DeepDungeonHelper-v1.0.2.6.zip)
- 最近修改日期：2026-12-26
- 1.0.2.6 更新（稳定性优化）：补全全四宫「挖宝藏」模式意外阵亡后的自动退本、删死档并重开循环恢复流程（含连续失败 3 次熔断保护）。
- 1.0.2.5 更新（稳定与效率优化）：优化正统优雷卡（U 宫）全模式「大漩涡」魔陶器使用逻辑——平时到手不再直接消耗，改为同时拉到 3 只及以上怪物进入仇恨时自动释放，兼顾多怪救急与清怪效率。
- 1.0.2.4 更新（稳定性小修）：修复盲踩挖出的隐藏宝藏箱（无感知光点）不可达时无法触发放弃导致传送门已开却原地等待的问题。
- 1.0.2.3 更新（功能与体验大更新）：新增 **「灵活动态偏移」独立开关**（默认关闭严格锁定当前偏移如 `-7`；开启后战斗优先全图找当前偏移可打怪再上浮、开箱采用房间感知安全门禁且被普通小怪挡路时先在深层清怪再安全上浮开箱）；死灵术士新增 **「紧急接手模式」**（支持副本内普通层/Boss 层直接接管手打/掉线存档，打完本组 10 层自动退本即停、绝不删档）；挖宝模式支持 **边打怪边踩隐藏宝藏** 并修复普通箱被误跳过；**「宝藏发现成就」模式正式开放全四宫**，重做极简道具逻辑（仅用感知宝藏/魔法效果解除/全景）并修复踩出宝藏后误报中断与 30 层以上准备存档边界误拦。
- 1.0.2.2 更新（挖宝开箱稳定性优化）：修复挖出隐藏宝藏后 `FallbackMoving` 已走到贴箱交互范围内（如 0.75m）却因无法凑近至 0.25m 触发 3 秒超时放弃不开箱的问题；修复存在被跳过的非顺路普通箱子时阻塞「放弃不可达宝藏」导致传送门已开却原地发呆死锁的问题。
- 1.0.2.1 更新（兼容性优化）：修复旧版本暂停爬塔后跨版本更新提示「探索设定与暂停时不同」无法续跑的问题；改为仅比对地宫、探索模式、起始层段等核心续跑维度，差异报错具体列明变更项（暂停时 vs 当前）；探索页新增「清除暂停状态」与「取消本组暂停」兜底按钮（仅清理插件本地暂停记录，绝不删除游戏内深宫存档）。
- 1.0.2.0 更新（重磅更新）：**全四宫挖宝模式上线**——死宫（1–10 / 51–60 层）、天宫（1–10 / 21–30 层）、U 宫（1–10 / 21–30 层）均开放独立入口单段 10 层挖宝循环，使用 Palantir 地图点位盲踩并配合「感知宝藏」（支持「寻宝」页切换到手即用或原生常规判定），全职业开放、通关自动删档重开；去除死宫/天宫/U宫的非妖宫分段宝藏上限，U 宫挖宝同步避让 3 只精英怪并正常统计宝藏；同时**修复动态偏移贴边回弹与 DoT 期间连报看不到目标迟滞**。
- 1.0.1.9 更新（效率与稳定性优化）：新增连通通道中段锚点（`OpenCorridorMidpoints`），拉怪优先直奔通道正中薄地板，避免在多门洞外沿来回折返；到达通道中段后怪物主动靠近时自动延长等待至最多 4.5s 且不被 3.5m 位移提前打断；修复申请/步进战斗偏移租约后内部 `CancelAttack` 回调 `Suspend()` 误释放自身租约导致的原地停顿。
- 1.0.1.8 更新（稳定优化）：大房间门洞拉扯扩搜至 95m（带最近门洞提前终止）并新增窄门洞单格吸附兜底；奔向门洞途中不被 3.5m 位移提前打断，远门洞按路程放宽单锚点超时至最多 16s；负偏移下攻击站位搜索设 1.5s 上限，彻底消除墙角长时间僵直。
- 1.0.1.7 更新：**动态偏移失效根因修复**（刷新发包偏移缓存，显示与实际一致，深宫外隐藏零偏移悬浮条）；**动态偏移+门洞拉扯闭环**（浅层拉仇恨后立即回深层、进仇恨秒回深层拉去门洞/薄地板，拉不动或耗尽再兜底上浮，非零偏移停滞上浮提速至 3.5s/2.5s，动作被拒 2s 触发，门洞怪不跟随时提前兜底）；**速刷练级全图开箱**（必须开完本层已勾选的金/银/铜箱子再进传送点，仍不挖宝，修复隔墙箱子被误判不可达）；**开箱稳定性修复**（先深偏移走到箱旁，再以 -2.0/-1.0/0m 细扫上浮，修复目标位置过高后不再上浮、进战打断后漏箱与远距离误抬）。
- 1.0.1.6 更新：**新增固定队组队模式**（队长/队员、ContentId 握手、自动排本与手动进本接管、队员确认进本与安全删档循环）与**高度偏移自动调整**（四宫逐级变浅细扫/失败补退、实时显示、安全同步脉冲、战斗/开箱自动临时抬升并恢复），并含 Boss 兜圈暂停加速、U 宫机制与日志精简。
- 1.0.1.5 更新：修复非零高度偏移战斗拉扯脱困与临时冷却切怪，保持当前偏移不归零；新增可达门洞/走廊锚点、耗尽收敛与 DoT 不中断拉扯，高优先级抢占/死亡/切层安全清理，降低贴门框导航失败与重复目标扫描。
- 外部依赖与预编译 DLL 的处理说明：[DeepDungeonHelper/src/libs/README.md](DeepDungeonHelper/src/libs/README.md)

## 说明

- 本仓库存放 `pluginmaster.json`，并托管 MiniToolbox_Combat 和 DeepDungeonHelper 的发布包和图标。
- 其余插件的安装包放在各自项目的 Release 中，下载链接指向对应仓库；每个插件独立发版，本仓库负责「索引」。
- `.gitignore` 采用白名单模式：允许 `.gitignore`、`README.md`、`pluginmaster.json` 、`MiniToolbox_Combat/` 和 `DeepDungeonHelper/` 被跟踪，避免误传构建产物。
- `pluginmaster.json` 由各插件的 `release.ps1` 按 `InternalName` 合并更新，不会覆盖其他插件条目；MiniToolbox_Combat 发布时同时更新仓库内的 `MiniToolbox_Combat/` 目录。

## MiniToolbox_Combat

- 当前版本：v1.2.6
- 作者：LeftEarbud
- 安装包：[MiniToolbox_Combat-v1.2.6.zip](https://raw.githubusercontent.com/imztm123/ZTMminitools/main/MiniToolbox_Combat/MiniToolbox_Combat-v1.2.6.zip)
- 图标：[icon.png](https://raw.githubusercontent.com/imztm123/ZTMminitools/main/MiniToolbox_Combat/images/icon.png)
- 公开指令：`/mtc` 打开或关闭面板；`/mtc-deep` 遁地参数 -7，进入地宫模式；`/mtc-ground` 遁地参数 0，回到地面；`/mtc leaveduty` 立即退本（需开启对应功能）；`/mtc instantreturn` 立即返回（需开启对应功能）。
- v1.2.2 重做界面字体渲染：按语义字号/字重生成独立高清字体（优先 Microsoft YaHei UI，失败自动回退），文字物理像素对齐、说明自动换行、单层 1px 阴影；新增「设置关于 → 界面外观」分组：面板透明度、85–150% 字体大小（5% 步长 + 快捷档位）、文字阴影、高对比度模式、恢复默认；字体缩放防抖重建并释放旧字体，卡片/按钮/输入框/行高按文字测量自适应；外观设置兼容旧配置并持久化。
- v1.2.1 修复关闭「移速」开关时的崩溃问题；动态 Hook 改为懒加载 + 常驻透传（关闭功能不再销毁/重建 Hook，仅插件卸载时统一释放），与 PromeRotation 等同样 Hook 移速函数的插件共存更稳；各功能 Detour 增加开关判断、空指针与异常保护。
- v1.2.0 采用全新五页界面，支持透明度、可拖动快捷图标、自定义热键、分项保存和离线授权。
- v1.2.6 更新：将离线授权说明中的测试群号更新为 1141438784。
- 本插件无任何收费项目，验证码获取仅需加群帮我测试就好，群号：1141438784。

## 新增一个插件

1. 在该插件项目里维护 `build.ps1` / `release.ps1`（本仓库通常只存索引）；
2. 发布时运行 `release.ps1 -Version x.y.z -Owner <用户> -Repo <插件仓库> -DistributionRepo <本仓库路径>`；
3. 脚本会按 `InternalName` 合并条目：已存在则原地替换，不存在则追加，其他插件条目原样保留；
4. 常规插件提交前有安全断言：`git status --porcelain` 只允许 `pluginmaster.json` 变更；托管在本仓库的插件还会同步其发布目录。

## 标签命名约定

同一 GitHub 仓库下 tag 全局唯一，因此各插件 Release 标签统一加前缀：

```
minerhelper-v1.0.3
vnavmesh-v1.2.3.16
```
