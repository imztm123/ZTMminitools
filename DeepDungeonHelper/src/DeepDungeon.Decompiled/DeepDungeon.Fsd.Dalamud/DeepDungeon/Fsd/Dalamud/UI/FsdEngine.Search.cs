using System;
using Dalamud.Bindings.ImGui;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string _searchQuery = "";
    private sealed record Feature(Page Page, Pane Pane, string Zh, string En, string Keywords)
    {
        public readonly string Traditional = L10n.ToTraditional(Zh+" "+Keywords);
        public bool Matches(string query) =>
            Zh.Contains(query,StringComparison.OrdinalIgnoreCase) || En.Contains(query,StringComparison.OrdinalIgnoreCase)
            || Keywords.Contains(query,StringComparison.OrdinalIgnoreCase) || Traditional.Contains(query,StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Feature[] Features = [
        new(Page.Explore,Pane.None,"探索计划","Run plan","模式 迷宫 职业 死宫 天宫 U宫 妖宫 死者宫殿 天之御柱 正统优雷卡 朝圣交错路 死灵术士 登顶 练级 组队 组队快速登顶 組隊快速登頂 登顶速刷 party summit rush 挖宝 定向挖宝 定向挖寶 目标宝藏 目標寶藏 最高入口 宝藏数量 实收数量 目标数量 停止条件 固定层段 hoard target sack quantity 陶片 紧急接手 从指定层接手登顶 从当前层接手登顶 指定层数 存档 续跑 接手登顶 necromancer summit leveling party climb from save takeover"),
        new(Page.Explore,Pane.None,"循环探索","Repeat","无限循环 无限次 次数 循环次数 总轮数 組隊無限循環 Unlimited loops 暂停 继续 启动 停止 日志 历史日志 层数 层段 樓層 時間 floor range 导出日志 战绩 收获统计 历史 探索记录 导出 CSV 效率 start stop pause history stats logs"),
        new(Page.Map,Pane.None,"楼层地图与特殊道具","Deep dungeon map and items","房间 地图 手动 道具 魔石 魔陶器 map items"),
        new(Page.Treasure,Pane.Hoard,"埋藏的宝藏","Accursed Hoard","盲踩 隐藏宝藏 感知宝藏 到手即用 仅在感知宝藏生效时探索 僅在感知寶藏生效時探索 挖宝 直觉 intuition only pickup"),
        new(Page.Treasure,Pane.Chests,"宝箱选择","Coffers","金箱 银箱 铜箱 开箱 chest 挖宝 开完本层所选宝箱再传送 全开 清箱 摸箱 sweep coffers"),
        new(Page.Treasure,Pane.Chests,"开箱交互","Interaction","开箱 交互 重试 retry"),
        new(Page.Treasure,Pane.Summary,"探索结算","Run summary","结算面板 战绩 统计 记录 stats"),
        new(Page.Treasure,Pane.Team,"固定队协作","Fixed party","组队 队员 队长 实时状态 面板 集合 team"),
        new(Page.Treasure,Pane.Grip,"聚魔装备兑换","Aetherpool exchange","聚魔柄 强化 保留 自动兑换 grip"),
        new(Page.Assist,Pane.Presets,"预设管理与分享","Manage and share presets","预设 模板 分类 评分 三维图 黑白名单 药水 药剂 自定义 V8 radar item profile 内置 自定义 复制 导入 导出 动态控时 残血自救 极限输出 收益优先 魔石清场 时间管理大师 残血战神 玻璃大炮 赌狗永不为奴 召唤师体验卡 preset template share clock stand cannon coffer primals"),
        new(Page.Assist,Pane.Rules,"魔陶器与专属道具规则","Pomander and special item rules","魔陶器 规则 保留 库存 满仓 腾格 金箱溢出时使用 金箱溢出時使用 续时 續時 刷新增益 gold coffer overflow refresh 登顶通用 条件 组合 优先级 魔石 亚灵体 魔香 item rule reserve trigger priority at capacity all climbs"),
        new(Page.Assist,Pane.Monsters,"怪物名单","Enemy lists","黑名单 白名单 怪物名单 避怪 避战 blacklist whitelist allow avoid"),
        new(Page.Assist,Pane.Potions,"恢复药剂","Potions","回血 恢复药 预设 库存 预警 阈值 复活 不死鸟 血量 藥水 healing preset"),
        new(Page.Assist,Pane.Strategy,"探索策略","Run strategy","魔陶器 原型 保留 优先级 道具决策 决策日志 远程威胁 item decisions 使用条件 自动使用 传送门 魔香 魔石 亚灵体 增加宝箱 改变敌人 解除诅咒 提高掉落 形态变化 Witching 感知宝藏 怪物名单 黑名单 白名单 预设 模板 简介 趣味 时间管理大师 残血战神 玻璃大炮 赌狗永不为奴 召唤师体验卡 分享 导入 导出 实况条件 styles description time health 魔法效果解除 强化攻击 强化防御 全景 咒印解除 大漩涡 缓速 恐慌装甲 减少敌人 重生 preset pomander serenity magicite incense demiclone blacklist whitelist"),
        new(Page.Assist,Pane.Potions,"自动进食","Food","食物 自动吃食物 吃饭 eat meal"),
        new(Page.Assist,Pane.Activity,"大厅错误保护","Lobby error protection","自动防止大厅错误关闭游戏 掉线重连 斷線重連 大廳錯誤 防掉线 lobby error reconnect disconnect"),
        new(Page.Assist,Pane.Activity,"自动登录","Auto-login","重登 掉线重连 自动登陆 自動登入 排队 排隊 角色ID 世界编号 角色编号 Content ID CID auto login reconnect queue"),
        new(Page.Assist,Pane.Activity,"自动探索防挂机","Inactivity prevention","挂机 掛機 閒置 无操作 無操作 強制退出 防掉线 afk idle automatic exploration"),
        new(Page.Assist,Pane.Boss,"自动位移","Automatic movement","自动走位 手动 手打 首领 Boss 躲避 走位 dodge manual"),
        new(Page.Assist,Pane.Movement,"移动辅助","Movement","分宫 四宫 冲刺 跳过状态 防击退 强制移动 防擊退 強制移動 提高移动速度 加速 移速 即刻传送 即刻傳送 瞬间传送 瞬間傳送 立即传送 立即傳送 免读条 免讀條 跳过读条 跳過讀條 传送加速 傳送加速 instant teleport teleport cast cast time aetheryte sprint knockback speed"),
        new(Page.Settings,Pane.Entrance,"探索设置","Run settings","自动前往深宫（入口） 自動前往深宮（入口） 自动前往迷宫入口 自動前往迷宮入口 出行方式 常规移动 常規移動 快速传送 快速傳送 智能潜水 智能潛水 飞行导航 飛行導航 不可用 回退 台服 travel mode normal travel quick travel smart dive fly flying unavailable fallback 自动步行 步行 寻路 导航 Navex vnavmesh walk navigation 传送 传送费用 水晶 乙太之光 傳送 集合 组队 入口 NPC teleport tp travel party gather entrance aetheryte"),
        new(Page.Settings,Pane.Appearance,"界面主题","Theme","随机 固定主题 永夜荒原 荒野烛火 荒野燭火 落星矿井 方块遗迹 Evernight Wilds 切换语言 简体中文 繁体中文 英语 英文 語言 語系 介面 language english"),
        new(Page.Settings,Pane.Desktop,"悬浮窗","Overlays","桌面悬浮窗 桌面懸浮窗 游戏内悬浮图标 图标大小 缩放 圖示大小 icon size scale 遊戲內懸浮圖示 插件图标 快捷入口 后台 窗口 透明 穿透 置顶 迷你状态条 mini desktop overlay launcher icon background"),
        new(Page.Settings,Pane.Privacy,"后台暂停画面渲染","Pause background rendering","后台屏蔽 禁止渲染 后台禁止渲染游戏画面 挂后台 节约资源 背景 顯示 算繪 GPU background display render"),
        new(Page.Settings,Pane.Privacy,"截图模式","Screenshot mode","截图显示 截圖顯示 截图隐私 截圖隱私 截图 截圖 姓名板 玩家ID 玩家姓名 隐藏名字 隱藏名字 隐藏玩家姓名 隱藏玩家姓名 隐藏聊天框 隱藏聊天框 hide chat 热键 熱鍵 快捷键 快捷鍵 截屏 隐私 隱私 稱號 称号 部队简称 screenshot nameplate privacy hotkey hide player names"),
        new(Page.Assist,Pane.Height,"高度偏移","Height offset","自动偏移 灵活动态偏移 遁地 热键 快捷键 y axis hotkey"),
        new(Page.Map,Pane.None,"地图设置","Map settings","内建 详细地图 底图 palantir"),
        new(Page.Settings,Pane.Commands,"快捷指令","Commands","命令 ddh 临时手动接管 快捷键 接管快捷键 手動接管 熱鍵 继续自动探索 manual takeover resume pause hotkey"),
        new(Page.Settings,Pane.Notices,"消息提醒","Notifications","声音 提示音 闪烁 提醒测试 sound"),
        new(Page.Settings,Pane.Remote,"远程消息提醒","Remote notifications","微信 推送 密钥 discord webhook PushPlus Server酱 指定楼层 重生 测试消息 通知 push"),
        new(Page.Help,Pane.About,"深宫引路人","Deep Dungeon Helper","说明 反馈 社区 Discord"),
        new(Page.Help,Pane.About,"特别鸣谢","Special thanks","Shinyu Rin chiy 狐狸 赞助 支持者 太阳 月亮 星星 transparent-duck supporters"),
        new(Page.Help,Pane.Audit,"探索配套","Companion plugins","自动输出 导航 Navex vnavmesh Palantir ACR AEAssist4 RSR 读条禁止位移 讀條禁止位移 读条禁止移动 防走断 移動限制 詠唱 cast movement"),
        new(Page.Help,Pane.Issues,"常见问题","Troubleshooting","不打怪 不出手 不进本 卡住 等待队友 选不到 视野 入口没反应 没生效 stuck npc not attacking"),
        new(Page.Help,Pane.Logs,"反馈与日志","Feedback and logs","导出日志 zip 异常 日志 历史 log export report"),
        new(Page.Explore,Pane.None,"接手与续跑","Takeover and resume","紧急接手 组队接手登顶 組隊接手登頂 临时手动接管 臨時手動接管 继续自动探索 复活 救援 续跑 指定层 存档 resume continue save manual control party takeover"),
        new(Page.Explore,Pane.None,"目标宝藏与停止条件","Target sack and limit","实收数量 停止条件 宝藏品级 target quantity"),
    ];

    internal static bool SearchContains(string query, string title) =>
        Array.Exists(Features,x=>x.Zh==title && x.Matches(query));

    private void DrawFeatureSearch()
    {
        float width = ImGui.GetContentRegionAvail().X;
        float field = Math.Clamp(width*0.32f,Em*8,Em*17);
        float x=ImGui.GetCursorPosX();
        string review=L10n.Text("出发检查","Preflight");
        if(ImGui.SmallButton(review+"##guideCheck"))RequestStartupReport();
        if(width>TextW(review)+field+Em*3.7f)
            ImGui.SameLine(x+width-field-ImGui.GetFrameHeight()-ImGui.GetStyle().ItemSpacing.X);
        DrawIcon(GuideIcons.Search);
        ImGui.SetNextItemWidth(-1);
        bool enter = ImGui.InputTextWithHint("##ddhSearch",L10n.Text("搜索功能…","Search features…"),ref _searchQuery,96, ImGuiInputTextFlags.EnterReturnsTrue);
        string query = _searchQuery.Trim();
        if (query.Length == 0) return;
        int results = 0;
        bool searching=ImGui.BeginChild("##ddhResults",new System.Numerics.Vector2(0,Math.Min(4.7f*Em,Math.Max(Em*2,ImGui.GetContentRegionAvail().Y-Em*6))));
        try
        {
            if (!searching) return;
            bool redirectedToStrategy=false;
            foreach (var item in Features)
            {
                if (!item.Matches(query)) continue;
                string label = item.Zh=="自动登录" ? LoginTitle : L10n.Text(item.Zh,item.En);
                if(!CanShow(item.Pane))
                {
                    if(redirectedToStrategy)continue;
                    redirectedToStrategy=true;
                    label=L10n.Text("探索策略 · 切换到自定义","Strategy · switch to custom");
                }
                else if(item.Pane==Pane.Strategy && redirectedToStrategy)continue;
                if (ImGui.Selectable(Pages[(int)item.Page]+"   ·   "+label+"###jump"+item.Zh) || enter)
                {
                    Show(item.Page,item.Pane);
                    if(item.Page==Page.Explore && !ProgressionPauseLocked && !IsRunActive)
                        _guideStep=item.Zh=="探索计划" ? 0 : 1;
                    ScrollToSection = CanShow(item.Pane) ? label : L10n.Text("探索策略","Run strategy");
                _focusThanks = item.Page == Page.Help && item.Zh == "特别鸣谢";
                    _focusGroup = item.Page==Page.Assist ? item.Zh : null;
                    _searchQuery = "";
                    return;
                }
                if (++results==5) break;
            }
            if (results == 0) ImGui.TextDisabled(L10n.Text("未找到功能，请缩短关键词。","No match. Try a shorter term."));
        }
        finally { ImGui.EndChild(); }
    }
}
