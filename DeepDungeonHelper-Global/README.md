# DeepDungeonHelper（深宫引路人国际服版）

**Experimental global build 1.0.3.5 · Dalamud API 15 · English game client**

This build has been compiled against global Dalamud 15.0.5.0 and tested offline. Live global gameplay, native integrations, Palantir availability, boss mechanics and third-party IPC still require verification. Start with a low floor, supervise your run and keep automatic grip exchange off until you verify the relevant NPC prompts.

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
- [Download the global build](DeepDungeonHelper-v1.0.3.5-global.zip). This build passed 860 offline tests. Global in-game testing is still pending.

## Install

1. Add this URL under Dalamud Settings → Experimental → Custom Plugin Repositories.
   `https://raw.githubusercontent.com/imztm123/ZTMminitools/main/DeepDungeonHelper-Global/pluginmaster.json`
2. Install **DeepDungeonHelper（深宫引路人国际服版）**. The global and CN builds use the same internal ID. Enable only one repository and one version in each launcher profile.
3. Enter `/ddh`. Check the Guide tab for Palantir and rotation requirements. Use `/ddh stop` to stop. The language button next to Lock theme switches between English and Chinese.

Navigation prefers Navex, then vnavmesh, then supported direct movements. Direct movement cannot route around obstacles. In Eureka Orthos, enable both automatic and dynamic offset and stay nearby.

Remote notifications are off by default. Settings → Remote notifications supports Discord webhooks, PushPlus and ServerChan Turbo. Use a private channel, protect the webhook URL and check delivery using Send test message. Every reader of the channel can see messages.

[Discord](https://discord.gg/9p9yw6bqPb) · [Shared source](../DeepDungeonHelper/src) · [License](../DeepDungeonHelper/LICENSE) · [Build dependencies and attribution](../DeepDungeonHelper/README.md)

Build the shared NewFolder3.csproj with `-c Release -p:DDHGlobal=true -p:DalamudLibPath=<path-to-global-Dalamud>` and the project dependencies. Use a clean rebuild when changing editions.

## 国际服测试说明

本次同步国服 1.0.3.4。新增非挖宝战绩、智能魔陶器与自定义规则、怪物名单、预设分享、固定队状态和两项远程提醒。支持挖宝出本后暂停，优化隐藏宝藏开箱、队长清怪、受控偏移、正统优雷卡 50 层及绕圈首领走位。

仅适用于国际服英文客户端测试。使用上方独立安装源，不能和国服版混装。初次默认英文，可在设置页固定主题旁切换中文。已完成离线测试，尚未验证国际服实机进本、导航、战斗和自动兑换。请先在低层值守测试，确认本机可用的 Palantir 和自动输出插件后再开始。

SHA-256 `09a5570190c9f8af11f303d77478df9477e085b2ac69b6145529670960df82cd`
