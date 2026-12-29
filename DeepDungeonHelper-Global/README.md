# DeepDungeonHelper（深宫引路人国际服版）

**Global build 1.0.3.7 · Dalamud API 15 · English game client**

This build has been compiled against global Dalamud 15.0.5.0 and verified in the live global client. Use with supervision on high floors; boss mechanics and third-party IPC depend on your own setup.

## Changes in 1.0.3.7

Improved Bounds of Sin escape and platform safety on Pilgrim’s Traverse 99, Eureka Orthos hazard avoidance and summit transitions, stalled attacks, party passage waits and grip exchange diagnostics.

## Changes in 1.0.3.6

- Per-area movement settings: auto-sprint, movement speed, knockback protection and forced movement can be configured together for all four deep dungeons or separately per dungeon.
- New mini status bar for non-hoard modes, with floor progress, estimated monster respawn, trap state, passage progress, aggro count, per-floor timers and active floor pomander effects. Available both in-game and as a desktop overlay with three themes. Respawn time is an estimate.
- Feature search under the main window title, supporting Simplified Chinese, Traditional Chinese and English keywords.
- Traditional Chinese interface option.
- Non-hoard accidental hoard pickups now use the hoard retry and recovery logic. A gold coffer interrupted by combat is kept as an objective after combat ends.
- Pomander updates: no automatic Magic Effect Removal after the passage opens, a new passage-open condition for custom rules, and a priority of 0 now disables automatic use including overflow handling.
- Eureka Orthos: temporary knockback protection and forced-movement handling during Proto-Kaliya at floor 80; out-of-combat Wide Anguish avoidance for Orthos Zaghnal on floors 93–95; avoidance for 22 enemy actions on floors 91–98.
- Fixed repeated failed party-lobby handshakes when the game censors part of the code, delayed aetherpool grip exchange after leaving duties, and the non-hoard mini bar now shows complete floor data by default while keeping the estimated respawn timer.

## Changes in 1.0.3.5

- Non-hoard summaries now track progress, pace, consumables, traps and revives. Review personal bests, job clear rates and deaths by floor range.
- Turn off Smart pomanders to customize reserves, conditions and priority by area, floor range and mode. Unspecified items retain the default strategy. Rules cover dungeon-specific items, magicite, demiclones and incense.
- Configure enemy lists and share up to 40 named presets. Presets contain potion thresholds, smart mode and item rules. Imported presets require manual activation.
- Added an optional live party panel and opt-in notifications for approaching a floor and triggering Raising.
- Pause hoard runs after the current set. Leaders help unlock the passage after finding the hoard. Blocked hoards now prioritize repositioning before limited combat.
- Improved recovery during petrification and other short disables, and charge handling on Eureka Orthos floor 50. Orbit fights suspend speed boosts and auto-sprint, cancel active Sprint and restore settings after combat.

## Changes in 1.0.3.4

Fixed unwanted pulls during combat, chest recovery and demiclone pickup retries. Improved Eureka Orthos floor 80 Barofield and Magnetism handling, and floor 99 arena edge and Thermal Divide positioning.

## Changes in 1.0.3.3

- When pulling, DDH prefers ordinary enemies over ranged and lethal enemies. In combat, it prioritizes lethal threats, mimics, then ranged enemies. Enemies on the avoid list are skipped unless they engage you.
- Fixed full demiclone slots in Eureka Orthos. When summoning is allowed, DDH uses Doga first, then Onion Knight, then Unei, and retries the silver coffer after a slot opens.
- Added potion presets for hoard hunts and climbs, plus a custom preset. Run history now shows the mode and total time. Only runs with at least one hoard contribute to the hourly average.
- Added stop warnings, job and rotation tips, and acknowledgements in the guide.
- [Download the global build](DeepDungeonHelper-v1.0.3.7-global.zip).

## Install

1. Add this URL under Dalamud Settings → Experimental → Custom Plugin Repositories.
   `https://raw.githubusercontent.com/imztm123/ZTMminitools/main/DeepDungeonHelper-Global/pluginmaster.json`
2. Install **DeepDungeonHelper（深宫引路人国际服版）**. The global and CN builds use the same internal ID. Enable only one repository and one version in each launcher profile.
3. Enter `/ddh`. Check the Guide tab for Palantir and rotation requirements. Use `/ddh stop` to stop. The language button next to Lock theme switches between English and Chinese.

Navigation prefers Navex, then vnavmesh, then supported direct movements. Direct movement cannot route around obstacles. In Eureka Orthos, enable both automatic and dynamic offset and stay nearby.

Remote notifications are off by default. Settings → Remote notifications supports Discord webhooks, PushPlus and ServerChan Turbo. Use a private channel, protect the webhook URL and check delivery using Send test message. Every reader of the channel can see messages.

[Discord](https://discord.gg/9p9yw6bqPb) · [Shared source](../DeepDungeonHelper/src) · [License](../DeepDungeonHelper/LICENSE) · [Build dependencies and attribution](../DeepDungeonHelper/README.md)

Build the shared NewFolder3.csproj with `-c Release -p:DDHGlobal=true -p:DalamudLibPath=<path-to-global-Dalamud>` and the project dependencies. Use a clean rebuild when changing editions.

## 国际服版说明

本次同步国服 1.0.3.5。新增四宫独立移动辅助、新版迷你状态条、功能搜索、繁体中文界面与正统优雷卡 91–98 层 22 个小怪技能避障；优化隐藏宝藏拾取、金宝箱漏开、魔陶器策略、80 层 BOSS 原型卡利亚及 93–95 层正统扎戈斧龙处理；修复组队暗号被屏蔽、聚魔柄兑换延迟和迷你状态条显示。国际服版已可正常使用。

适用于国际服英文客户端。使用上方独立安装源，不能和国服版混装。初次默认英文，可在设置页固定主题旁切换中文。建议先在低层熟悉流程，确认本机可用的 Palantir 和自动输出插件后再开始。

SHA-256 `748d854de90bbdcb4aceeb410434a0836b764c411e21a1451195a49d983d940a`
