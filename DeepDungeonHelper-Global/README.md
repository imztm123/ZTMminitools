# DeepDungeonHelper（深宫引路人国际服版）

**Experimental global build 1.0.3.1 · Dalamud API 15 · English game client**

This build has been compiled against global Dalamud 15.0.5.0 and tested offline. Live global gameplay, native integrations, Palantir availability, boss mechanics and third-party IPC still require verification. Start with a low floor, supervise your run and keep automatic grip exchange off until you verify the relevant NPC prompts.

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

仅适用于国际服英文客户端测试。使用上方独立安装源，不能和国服版混装。初次默认英文，可在设置页固定主题旁切换中文。已完成离线测试，尚未验证国际服实机进本、导航、战斗和自动兑换。请先在低层值守测试，确认本机可用的 Palantir 和自动输出插件后再开始。

SHA-256 `be634a7332512389a10b0f082a6da420ee83454c28329c27963bbc4b55bb1e9d`
