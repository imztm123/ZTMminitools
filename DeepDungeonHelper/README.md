# 深宫引路人 / Deep Dungeon Helper

一个面向《最终幻想 XIV》深层迷宫（死者宫殿、天之御柱、正统优雷卡、朝圣交错路）的 Dalamud 插件，提供探索规划、楼层地图、移动辅助、自动恢复药、通关退本与宝箱交互辅助等功能。游戏内使用 `/ddh` 打开面板。

当前版本：`1.0.1.6`。发布包：[`DeepDungeonHelper-v1.0.1.6.zip`](DeepDungeonHelper-v1.0.1.6.zip)。

## 署名与修改声明

- 本项目基于开源项目 [`transparent-duck/NewFolder3`](https://github.com/transparent-duck/NewFolder3) 二次修改与扩展。
- 原项目版权声明：`[待确认：transparent-duck/NewFolder3 的版权持有人及年份]`。现有工作区源码、上游 README 与 LICENSE 未提供明确的个人版权行，因此此处保留占位符，未编造版权信息。
- 修改者：`LeftEarbud`
- 最近修改日期：`2026-12-25`
- 主要改动：
  - 重做全中文界面与「说明」页；
  - 新增/调整深宫移动辅助、自动恢复药、感知宝藏到手即用等辅助功能；
  - 优化通关退本时序与等待重试；
  - 修复宝箱区域不可达时的单次普通寻路兜底与区域缓存重置；
  - 修正界面配套插件名称与开源协议声明。

## 1.0.1.6 更新

- 修复非零高度偏移下已仇恨怪站在局部挡视线地板时攻击站位搜索全空、原地 `hold fire` 的问题：在保持当前 `CurrentYOffset` 的前提下，自动选择可达门洞/房间中心/宽走廊锚点拉扯脱困，并在目标位移或可攻击站位恢复后交回正常攻击导航。
- 新增临时冷却切怪与 `PullExhausted` 收敛：仅 0m 模式在存在替代已仇恨目标时排除阻塞目标；耗尽目标不再每 8 秒循环重试；统一帧时钟与目标可用性快照，存活但暂不可选目标不再误清冷却。
- 修复 DoT/延迟伤害途中掐断拉扯并重置轮次的问题；玩家死亡、脱战、切层与高优先级 Op 抢占现在都会正确清理或暂停拉扯运动；门洞锚点增加 3×3 净空吸附。

## 1.0.1.4 更新

- 重做并替换正统优雷卡全部 21 张 v2 底图：基于客户端离线碰撞与 DotRecast 重新烘焙，修复房间内部障碍缺失、高台立面/斜坡侧沿漏画、墙外孤立白色装饰台面及桥面过宽等问题；20 张常规图运行期膨胀后 21 房间中心与全部门洞均保持单连通。
- 100 层结果图扩展为 `1820×2080` 完整区域，补齐圆形 Boss 房至外部通道/入口段的连通地形；同步修复离线提取的欧拉旋转、Analytic/Box 几何、动态门过滤与三维多跨度连通处理。
- 导航桥面同步包含 r1–r6/热修：外推/门洞/低打高跨层检测、阻挡路线快速失败、撞墙点临时禁行网格及并发安全快照。

## 1.0.1.3 更新

- 新增「速刷练级」模式：全四宫通用，支持死宫 `1/51`、天宫 `1/21`、U 宫 `1/21`、妖宫 `1/21/31/51/71` 共 11 个直接入口的新建档单 10 层循环；全职业开放并走常规避障，使用近战职业时请勿开启偏移。
- 速刷模式不挖宝；金／银／铜宝箱可在「寻宝」页自由勾选，默认开金银箱、关铜箱；支持安全／视野等安全道具加速、天宫魔石与 U 宫普通层亚灵体辅助，严格保持变身、敌人变化、感知宝藏与原型魔科学器黑名单。
- 速刷单轮通关或团灭自动删档并按原入口重开，连续失败 3 次自动熔断并保留现场与存档；暂停失效提示在切换配置或成功启动新任务后清理，配置校验兼容全部宝箱组合及旧版 JSON 升级。

## 1.0.1.2 更新

- 修复团灭退本恢复：仅以原生「最终成绩」窗口（`DeepDungeonResult`）作为 DeepProgression 死亡失败判定依据，移除秒数倒计时兜底，避免 Raising 复活消耗瞬间误判失败与误删档。
- 新增连续失败 3 次熔断保护：第 1/2 次失败正常删归属档重开，第 3 次连续失败停止并保留现场与存档；中途任意层段通关后连续失败计数清零。
- 「导出日志」统一输出到「打开快照目录」对应的 `DeepDungeonRuns\Incidents` 目录并自动创建目录；打包仅收集最近三天的运行日志与 `*.jsonl` 快照，不读取或重复打包历史 `.zip`。

## 1.0.1.1 更新

- 新增「正统优雷卡」1–100 层全量支持：接入 21 张离线底图，按实测走廊桩宽与门框轴生成带纵坡的窄桥，补齐真实柱子/障碍碰撞、99→100 传送与 100 层「正统神典石」终局确认。
- 补齐 U 宫亚灵体 Boss/银箱优先级与同层互斥策略；通用恢复药支持 8 款手动单选、HQ 优先与自动使用。
- 开放 U 宫 1–100 层深层攻略、自动删档重开与暂停档案；优化说明页并新增 QQ 群引导、群号一键复制与独立仓库链接。

## 1.0.0.9 更新

- 新增「迷你悬浮状态条」：主窗口标题栏新增切换入口，支持主窗/迷你窗/全隐藏三态；迷你条展示楼层、实时动作、语义色、悬停详情与只读宝藏统计，支持拖动与位置记忆，关闭窗口不影响后台探索。
- 新增「消息提醒」设置：可独立开启提示音与后台任务栏闪烁，支持探索异常停止、全部循环完成与角色死亡提醒；折叠区支持试听提示音及 3 秒后台闪烁测试。
- 新增启动前配套体检：Palantir 全模式强拦截、自动输出与 vnavmesh 提示；设置页新增同源快捷指令表，首页新增快照目录入口。
- 首页当前状态与 `/ddh status` 统一消费只读实时动作快照；命令统一为 `/ddh`，移除旧 `/newfolder3`、`fsd` 中间词与 `/cc` 帮助；收获统计移除「通过层数」「均层耗时」并调整为紧凑卡片。

## 1.0.0.8 更新

- 新增「探索」页底部会话级「收获统计」：有效时长、通过层数、已挖宝藏、跳过宝藏、异常记录、均层耗时与每小时宝藏。
- 支持「重置统计」与「复制战绩」，统计仅保存在内存中，插件重启自动归零。
- 包含 1.0.0.7 的隐藏宝藏空转修复、开箱不可达恢复状态机、临时零偏移微步同步及异常精简快照导出。

## 1.0.0.7 更新

- 修复隐藏宝藏重试耗尽后的楼层空转死锁，并对纯发呆状态新增 15 秒重算与 60 秒止损看门狗。
- 重构开箱不可达恢复状态机，解除贴脸后对区域导航到达回执的强绑定，并补齐临时零偏移后的近距离微步同步。
- 新增关键异常自动异步保存精简快照、聊天栏友好提示，并让「导出日志」同步打包 `Incidents/` 快照。

## 1.0.0.6 更新

- 自动输出新增内置 `AEAssist4` 选项，排序位于现有内置插件之后、「自定义」之前。
- 探索配套可识别 `AEAssist4` 的安装状态并显示版本信息。
- 接入 `/ae start` 与 `/ae stop` 启停控制，并保持输出状态变化时按需派发命令。
- 「说明」页最近修改日期更新为 `2026-12-23`。

## 1.0.0.5 更新

- 挖宝隐藏宝藏：新增高度偏移运行时临时暂停；不可达时使用约 `0.35m` 真实微步兜底，并保留原有开箱与重试逻辑。
- 脱战盯怪：无进度连续拒绝达到 3 次后切换目标；进入战斗、目标掉血或目标切换时重置计数。
- 诊断日志：`coord-tick` 仅在状态键变化、水平位移达到 `0.5m` 或 `1.5s` 心跳时写入；诊断初始化事件记录 `hostVersion`。
- 移动降级：无 `vnavmesh` 或导航网格未就绪时，城外入口 NPC、删档流程 NPC 与休息区出口支持原生直线移动；到达、战斗、死亡、过图、超时或卡墙时立即释放控制权。

## 协议与免责

本插件整体遵循 **GNU GPLv3** 协议发布，按现状（AS IS）提供，**不提供任何形式的质保（NO WARRANTY）**，不附加任何额外限制。使用风险由使用者自行承担。完整协议原文见 [`LICENSE`](LICENSE)。

## 安装

1. 在游戏内打开 `/xlplugins`。
2. 进入「设置 → 插件 → 第三方插件」。
3. 添加以下插件库地址：

   ```text
   https://raw.githubusercontent.com/imztm123/ZTMminitools/main/pluginmaster.json
   ```

4. 保存后搜索「深宫引路人」并安装。
5. 使用 `/ddh` 打开面板。

本目录同时保留各版本的发布压缩包（`DeepDungeonHelper-v*.zip`）与图标。

## 源码与构建

完整源码位于 [`src/`](src/)。独立仓库：[`imztm123/DeepDungeonHelper`](https://github.com/imztm123/DeepDungeonHelper)，由主库 [`imztm123/ZTMminitools`](https://github.com/imztm123/ZTMminitools) 的 `DeepDungeonHelper/` 目录同步，主库为单一事实源；本目录工程只引用目录内项目与 `src/libs/` 外部依赖，不依赖父目录其他文件。

```text
src/DeepDungeon.Decompiled/   Core、Runtime、Dalamud 与离线测试工程
src/NewFolder3.Decompiled/    品牌化宿主工程
src/libs/                     外部依赖放置目录与依赖说明
```

外部依赖（特别是 `DeepDungeon.MechanicRuntime.dll`）未随公开源码提交，原因与逐项清单见 [`src/libs/README.md`](src/libs/README.md)。将已获授权的依赖放入 `src/libs/` 后，在 `src/DeepDungeon.Decompiled/` 下执行：

```powershell
dotnet build .\DeepDungeon.Fsd.Core\DeepDungeon.Fsd.Core.csproj -c Release -t:Rebuild
dotnet build .\DeepDungeon.Fsd.Runtime\DeepDungeon.Fsd.Runtime.csproj -c Release -t:Rebuild
dotnet build .\DeepDungeon.Fsd.Dalamud\DeepDungeon.Fsd.Dalamud.csproj -c Release -t:Rebuild
dotnet build .\FsdInteractionChecks\FsdInteractionChecks.csproj -c Release -t:Rebuild
dotnet test .\FsdInteractionChecks\FsdInteractionChecks.csproj -c Release --no-build
```

宿主工程位于 `src/NewFolder3.Decompiled/`，构建需要 .NET 10 SDK、Dalamud 开发库以及上述 `src/libs/` 外部依赖。工程默认使用 `$(APPDATA)\XIVLauncherCN\addon\Hooks\dev` 查找 Dalamud 库，也可通过 `-p:DalamudLibPath=...` 覆盖。

## 自愿赞助

插件与源码完全免费。若愿意支持维护，可通过爱发电自愿赞助：

```text
https://ifdian.net/a/LeftEarbud
```

赞助纯属自愿，不构成付费墙或功能解锁条件。
