# DeepDungeonHelper（深宫引路人国际服版）

**Global build 1.0.6.5 · Dalamud API 15 · English game client**

Built for the English game client using global Dalamud API 15. Stay nearby on high floors. Boss mechanics and third-party integrations depend on your setup.

## Changes in 1.0.6.5

- All four Deep Dungeons now support party exploration during Weakness and Brink of Death. After the initial HP and safety checks, players can scout, open assigned coffers and gather at the passage. Protection follows the player to the next floor.
- Weakened players can defend themselves and dodge attacks but will not initiate combat. Waiting for recovery does not trigger an idle stop. Existing party checks and revival assignments still apply.
- The party checks for Weakness before pulling a boss. If combat starts, fighting and dodging take priority. The panel shows the remaining duration when available. Solo recovery is unchanged.

## Changes in 1.0.6.4

- In all four Deep Dungeons, solo and party Hoard runs now check nearby, reachable positions with clear sight at the current height before trying to open a revealed coffer. Targeted runs use this only during the collection stage.
- With flexible dynamic offset enabled, the designated looter first looks for a shot at the current height. A ranged job may briefly move up from a safe firing position to engage one isolated blocker. Nearby mimics, high-risk enemies and unsafe groups veto the attempt. Only the leader initiates this in a party.
- If access is unsafe, DDH can do other work on the same floor and revisit the coffer at most once. It checks the area again on arrival. Skipped coffers do not count as loot. Exported logs include the chosen stand, stop reason and revisit decision.

## Changes in 1.0.6.3

- Fixed map and item icon jitter at certain window sizes by reserving scrollbar space on the Map page.
- After a revival, DDH waits for Weakness to clear only when combat has ended and the boss reset is confirmed. It then follows your existing item strategy before pulling again. An active fight takes priority and the duty clock keeps running.
- Setup review, guided setup and preflight now remind you to allow movement while casting in your rotation plugin. DDH does not change that setting or prevent you from starting.
- Boss orbit direction, radius and speed are unchanged.

## Changes in 1.0.6.2

- Optional lobby error protection and auto-login are available under **Assist → Idle prevention**. Both default to off. Guided setup links to each option. The preflight note can be skipped.
- Choose **Use this character** or enter the numeric Content ID, optionally followed by `@worldID`. Enable auto-login after binding. An existing game session is required. Avoid duplicate features in DR.
- On startup or a confirmed disconnect, DDH attempts to log in with the selected character. It leaves active queues alone and retries interrupted connections a limited number of times. Manual logout stays at the title screen. DDH does not renew credentials or start a new run.
- A fallen party member checks incoming Raise prompts, including when another dialog is open. Return-to-start and exit prompts are excluded.
- After revival on ordinary floors, check HP and supplies. While weakened, collect eligible coffers or wait without triggering the idle timeout. Self-defense remains available. The duty clock keeps running.
- Reduce repeated targeting of enemies without a viable attack position. Three high-risk Orthos enemies now have lethal pull priority and are avoided by default.
- Fix coffer retries after an ally has collected the loot. Enhanced coffer interaction can be set per player before the run. Fix facing delays during repeated entrance NPC interactions.
- Bind manual control in **Settings → Commands**. Press again to resume. The height shortcut now toggles the preset and zero. Added an anonymous Star supporter.

## Changes in 1.0.6.1

- Fixed extended target clearing on Pilgrim’s Traverse F99 when one boss reaches 1 HP and the player needs the other color. Existing spike, movement lock and Drain Aether checks stay in effect. PT F90 now enables knockback protection during combat and restores the previous setting afterward.
- Party Climb and Party Summit Rush now offer Set count and Unlimited. All players must match modes and limits before starting. Only a verified new save may be reset after the entire party has received its rewards and another climb is due. The last save is kept.
- When resuming solo or with the original party, the default is one climb. The resumed climb counts as the first. The original save stays intact. Further climbs require a free slot for each player. A single-set takeover still stops after that set.
- Resize the in-game icon from 60% to 200% under Settings → Overlays. Reset its size or position separately. Targeted hoard members can see the leader’s stop condition. Added Shinyu to the Moon tier of Special thanks.

## Changes in 1.0.5.10

- Take control pauses local automation in solo and fixed-party runs. Select Resume auto in the same set. The duty timer continues. Stop and Pause after set remain separate.
- Party Climb and Party Summit Rush now accept ranged jobs and healers in all four dungeons. Everyone selects Resume party to take over the current floor or use the highest common save outside. Choose a slot if both saves match. A takeover never creates or resets saves.
- One survivor at a time handles revival. The party clears threats before surfacing at a charged return device. After 90 seconds without progress, automation waits for help and uses your error notification settings. It resumes after 3 seconds of stable recovery unless you choose Stay manual.
- Updated the run controls and mini bar. Background rendering suppression defaults to off for new settings. Added duty exit diagnostics without changing retry timing.

## Changes in 1.0.5.9

- Fixed stalled summit loops after Pilgrim’s Traverse 100. All four dungeons still verify immediate drops. When a specific reward is registered for a confirmed interaction and clear, DDH can leave normally and check the inventory increase after exit. No credit, save reset or restart until receipt is verified.
- Fixed repeated climbs stopping in the Palace or Heaven-on-High reward room. Manual holds and save protections remain in effect.
- Fixed repeated pulls of the same enemy resetting to full HP, seen on Heaven-on-High 66. DDH tries another reachable attack position, then temporarily skips initiating that pull if the resets continue. Active combat still takes priority.

## Changes in 1.0.5.8

- Fixed a clipped bronze coffer checkbox under Loot → Coffers & passage. Coffer options now wrap to fit the available space.
- Aligned enemy lists, height offset values and slider labels. Coordinate fields, the key picker and community links now fit narrower windows.
- All themes and languages use the current font and control sizes. Chest choices, party permissions and run logic are unchanged.

## Changes in 1.0.5.7

- Improved movement when Brutal Halo overlaps Zealous Glower on floor 70 of Pilgrim's Traverse. On floor 10 of Eureka Orthos, DDH looks for a safer position near mine edges. The original fallback and 64-check limit remain in place.
- Added V9 presets and Gold coffer overflow. When a coffer offers a fourth Strength, Steel or Pilgrim’s Haste, DDH can refresh the buff and try the coffer again. Updated all five built-in presets.
- Improved shortcut binding for screenshot mode and quick offset. Pick key lets you select a shortcut with the mouse. Instant teleport is now off by default. Saved choices are preserved.
- Gold coffer overflow is separate from the full inventory trigger. Each coffer is checked independently, even after the passage opens. Reserves, stock conditions, party permissions and exclusive groups still apply. V1–V8 imports remain supported. Saved presets and copies are unchanged.
- DDH allows time to start moving where possible. If your character waits for a cast to finish before moving, check the movement options in your rotation plugin.

## Changes in 1.0.5.6

- DDH checks that your character is facing the entrance NPC before interacting. This helps when returning after a grip exchange, checking a save or continuing a run.
- On floor 90 of Pilgrim's Traverse, DDH checks the circles, knockback path, landing and follow-up line attacks together. Several other bosses, including floors 40 and 70 of Eureka Orthos, get an extra route search. The normal plan runs first. Late or unsafe alternatives are discarded.
- Improved exit searches on large Heaven-on-High floors, early movement on floor 99 of Eureka Orthos and summit reward checks. Hoard runs can search only while Intuition is active. Solo players get a warning when targeting difficult high-floor sacks.
- Added an in-game launcher icon, an option to pause background rendering and an instant teleport setting on supported clients. Log selection now shows floor numbers.

## Changes in 1.0.5.5

- Fixed floor 70 of Pilgrim's Traverse when Disorienting Groan overlaps the halo spheres: DDH now keeps you inside the current safe hole, fills in future donut forecasts, and waits for the ring to actually resolve before moving to the next hole or the knockback center.
- Fixed a false inactivity-expulsion stop after a normal clear or a deliberate exit. A native 914 message after completion no longer cancels the run; a genuine in-duty inactivity removal still stops the run and preserves the save.
- Improved automatic inactivity prevention with more candidate keys, avoiding lock keys, game-bound keys and DDH hotkeys. Casting and animation locks no longer block dispatch, and send and client feedback are recorded.

## Changes in 1.0.5.4

- Guided setup walks through the goal, plan and final checks. DDH remembers your choice of guided or quick setup. Reorganized the six pages and refreshed all three themes. Map options stay on the map and credits are under About.
- Turn off smart pomanders to access custom presets and rules. V8 presets can include enemy lists, potion choices, auto-use settings and author ratings. Import saves a copy. Select Apply to use it. Earlier presets remain supported.
- All climbs covers solo and party climbs, including rush runs. The new inventory-full trigger checks a stack of three or a full shared bar on a normal floor before the passage opens. Individual reserves and per-floor groups still apply.
- Smart climbs can spend a spare Petrification, Frailty, Lethargy, Strength, Steel or Raising at capacity. Chest recovery checks eligibility and waits for confirmation before trying the same chest again.
- Improved targeting, facing and approach to entrance NPCs after a grip exchange or a duty. Retries are bounded and party and save checks remain in place.

## Changes in 1.0.5.3

- Fixed a party run stopping with a navigation error while already inside the passage circle. DDH checks the live passage and the player's position, waits for the party and still requires a confirmed floor change.
- Rescue movement releases navigation when a party member is revived manually, the rescue target changes or the party moves to another floor. An unreachable teammate can no longer tie up navigation indefinitely.
- Reduced the mechanic library to about 12.5 MB. Mechanics for all four Deep Dungeons and DDH's custom handling are retained. The full build remains available to developers.

## Changes in 1.0.5.2

- Added Target hoard to solo and party hoard runs. Select one of 13 regular sacks across all four dungeons. Fixed sets remain the default.
- Start at the highest eligible entrance. Use leveling strategies until the target tier, then switch to hoard discovery. Continue the same save every ten floors. Only reset the new save at the end of the tier.
- Stop after full routes or new sacks received, or repeat indefinitely. Inventory increases are checked after leaving each set. Reaching the goal early keeps the unfinished save. Pauses last until plugin unload.
- In a fixed party, everyone selects Target hoard and keeps one slot free. Members follow the leader’s target and stop rule. Players verify their own totals without summing the party. Ambiguous saves or rewards halt the run.

## Changes in 1.0.5.1

- Fixed repeated turnarounds between a coffer and enemies on floor 32 of Pilgrim’s Traverse when the passage object moved in and out of view. Combat, confirmed hoards and newly opened passages still take priority.
- During a room search, repeatedly losing the same distant target after a second enemy appears no longer interrupts the search. Enemies already in combat still take priority.
- Inactivity prevention is on by default under Assist. It requires no key binding and only runs inside automatic duties. It yields to manual input, casts and interactions. Take over if the game warns of inactivity. Effectiveness still needs in-game verification.
- Confirmed removal for inactivity stops the run and preserves the save even when prevention is off.

## Changes in 1.0.4.10

- Fixed backtracking between coffers as they enter and leave view on large Heaven-on-High floors.
- Pilgrim’s Traverse 30 checks both directions around the ring during Divine Favor. A platform detour needs a safe way back. Other mechanics keep their existing safety checks.
- Pilgrim’s Traverse 50 now treats Pit Ambush as a 6m damage radius. The 5m chase step is unchanged.
- Pilgrim’s Traverse 90 rechecks the route and knockback landing when Hot Iron overlaps Skinflayer.
- Eureka Orthos 40 starts preparing movement during Twister and Twisting Dive casts. The route accounts for wind circles, the dive and other players without adding cast cancellations.

## Changes in 1.0.4.9

- Fixed a stall across all four deep dungeons when an Accursed Hoard marker or banded coffer appeared after the floor was initially marked empty.
- After exhausting the existing retries, DDH resumes combat or heads to the exit once all other treasure work is complete. Skipped coffers do not count as loot.
- Exported logs now show updated Hoard evidence, remaining tasks and the final decision.

## Changes in 1.0.4.8

- Across all four deep dungeons, DDH keeps the first target while waiting for combat to begin. It pauses new pulls near coffers and while retrying them. Existing fights, party support and necessary clearance continue.
- In Heaven-on-High, DDH avoids suspected false beacons. If no safe exit is visible, it checks other marked rooms, then the remaining reachable rooms and doorways. If the search ends without a safe exit, DDH asks you to take over.
- The Moon supporter 狐狸 now appears under the same name in all interface languages.

## Changes in 1.0.4.7

- Fixed repeated save selection during re-entry across all four deep dungeons. DDH waits for a stable menu and stops with the save preserved if a response is unclear. Existing defeat recovery and repeat settings still apply.
- Exported logs now include a record before each entry interaction and reasons for waiting.

## Changes in 1.0.4.6

- Use Settings → Screenshot mode to hide player names, titles, free company tags and native chat. Wait for a redraw. Check your party list, target bar and other overlays before sharing.
- Solo hoard runs can sweep reachable rooms for selected coffers before leaving. Existing skip limits and party roles still apply.
- Assist → Automatic movement is optional for manual boss fights. You control pulls and attacks. Automated runs use their own movement and preserve your preference.
- Added plugin recommendations and Special thanks. [Support DDH on Patreon](https://www.patreon.com/17395251/join).

## Changes in 1.0.4.5

- Fixed a gap between navigation and interaction range that could leave the character standing just short of the entrance NPC, especially between sets of ten floors.
- Automatic travel can move closer once along a ground route after two unanswered interactions. A dialog, a queue or a party member leaving the gathering area cancels this extra walk.
- Party gathering, identity, readiness and save checks are unchanged. Exported logs now include entrance distance and interaction attempts.

## Changes in 1.0.4.4

- Adds Party Summit Rush for all four deep dungeons. Start together at the highest entrance, use Party Climb item rules and keep the save after one climb. Improves party save checks and floor mismatch messages, sprint scheduling, hoard navigation, and lantern selection in Heaven-on-High. Reduces false positioning retries when Closed Position fails.
- All members must update and select Party Summit Rush. Unlock the entrance and keep a free save slot for each member. Starting floors are 51 for Palace, 21 for Heaven and Orthos, and 71 for Pilgrim’s Traverse.
- Lantern preference is provisional. If the observations conflict or the path is unsafe, DDH keeps its usual exit rules.

## Changes in 1.0.4.3

- All four dungeons now match grip recipes by unique label and skip unavailable exchanges. Hoard Discovery and Aetherpool runs check for stale entrance dialogs before moving. Added wait and recovery diagnostics.

## Changes in 1.0.4.2

- Fixes party leaders getting stuck at dungeon entrances during climbs, hoard hunts and fixed-party leveling. Rechecks everyone before entry. Improves boss exit dialog recognition and prompts for manual intervention on timeout. Distinguishes self-casts such as Umbral Soul from enemy attacks and retries stalled rotations.

## Changes in 1.0.4.1

- Hotfix: Restored configured movement speed and auto-sprint on the final reward floors (Palace of the Dead 200 and Heaven-on-High, Eureka Orthos and Pilgrim’s Traverse 100). Height offset remains disabled on these floors.

## Changes in 1.0.3.10

- Automatic entrance travel defaults to standard navigation and can be disabled. Fast travel is optional and carries risk.
- Added first-use guidance and live travel status. Party leaders wait for everyone at the entrance.
- Improved mounted travel and Mor Dhona transfers. Fixed waiting for the reward object to load on Orthos floor 100.
- Restored configured movement speed and auto-sprint on final reward floors while keeping height offset off. Automatic exit still requires a verified reward increase.

## Changes in 1.0.3.9

- Silver coffers no longer loop when the shared slot for magicite, demiclones or incenses is full. If your rules protect the remaining supplies, DDH skips the coffer and can try again once space opens on the same floor.
- Custom Orthos Storms rules accept a minimum enemy count (0–32) and a cooldown (0–3600 seconds). Zero disables that extra limit. Smart and default timing keep the three-enemy threshold and 30-second cooldown. Existing trigger and reserve rules still apply.
- Presets with the new Storms settings use V7. V1–V6 imports remain supported. Select Apply after importing.
- Improved gaze handling across all four deep dungeons, including simultaneous casts, facing corrections and high-floor hazards in Orthos.
- Height offsets pause outside active deep dungeon floors and during transitions.
- Eligible solo runs can clear their own newly created save and retry after a verified duty timeout. DDH checks the character, job, slot and floor set. This rule excludes takeovers, parties and unconfirmed exits.
- If legacy settings cannot be imported, DDH keeps the original file, starts with defaults and prompts you to review your settings.

## Changes in 1.0.3.8

- Resume a solo climb from an existing save or the current floor. The separate single-set takeover stops after the current set.
- Review your setup, browse five built-in presets and organize your own presets. V6 supports descriptions and imports V1–V5 presets. Select Apply after importing to activate a preset.
- Smart item use now holds supplies for later floors and bosses. In Orthos, save two demiclones through floor 90, use the surplus in combat on floors 91–98 and prioritize Onion Knight on floor 99. Custom rules support floor effect combinations, ranged threats, shared inventory and per-floor groups.
- Improved boss pulls, movement during overlapping dragon heads and wing attacks on Orthos floor 30, high-floor gaze and blade mechanics, and escape routes on Pilgrim’s Traverse floor 99.
- Summit navigation retries with alternative approaches. DDH checks for an increase in the reward item count before leaving. If it cannot verify the reward, it stops for manual review. Summit notifications trigger on reaching the final floor.
- Updated all three themes, feature search, coffer icons, grip exchanges and KO notifications. Review recent item decisions and export a run by date. Local community notices can be turned off in notification settings.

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
- [Download the global build](DeepDungeonHelper-v1.0.6.5-global.zip).

## Install

1. Add this URL under Dalamud Settings → Experimental → Custom Plugin Repositories.
   `https://raw.githubusercontent.com/imztm123/ZTMminitools/main/DeepDungeonHelper-Global/pluginmaster.json`
2. Install **DeepDungeonHelper（深宫引路人国际服版）**. The global, TW and CN builds share an internal ID. Enable only one repository and one version in each launcher profile.
3. Enter `/ddh`. Check the Guide tab for Palantir and rotation requirements. Use `/ddh stop` to stop. Use the language button next to Lock theme to choose English, Simplified Chinese or Traditional Chinese.

Navigation prefers Navex, then vnavmesh, then supported direct movements. Direct movement cannot route around obstacles. In Eureka Orthos, enable both automatic and dynamic offset and stay nearby.

Remote notifications are off by default. Settings → Remote notifications supports Discord webhooks, PushPlus and ServerChan Turbo. Use a private channel, protect the webhook URL and check delivery using Send test message. Every reader of the channel can see messages.

[Discord](https://discord.gg/9p9yw6bqPb) · [Shared source](../DeepDungeonHelper/src) · [License](../DeepDungeonHelper/LICENSE) · [Build dependencies and attribution](../DeepDungeonHelper/README.md)

Build the shared NewFolder3.csproj with `-c Release -p:DDHGlobal=true -p:DalamudLibPath=<path-to-global-Dalamud>` and the project dependencies. This release uses the pinned Global library pair selected by `-p:DDHGlobalDrTest=true`. Use a clean rebuild when changing editions.

## 国际服版说明

本次同步国服 1.0.5.3。四宫登顶新增满仓使用条件，天宫石化等道具在普通层可用一份腾位，魔石、亚灵体、魔香按共享栏判断并保留关键单品。新增引导式配置和 V8 预设分享，优化聚魔柄兑换后返回入口 NPC 的交互。

适用于国际服英文客户端。使用上方独立安装源，不能和国服版混装。初次默认英文，可在设置页固定主题旁切换中文。建议先在低层熟悉流程，确认本机可用的 Palantir 和自动输出插件后再开始。

SHA-256 `2de676a8efba15a70a9fd0643112dbc16e0da886506c0af9143b8255c3f7e0b3`
