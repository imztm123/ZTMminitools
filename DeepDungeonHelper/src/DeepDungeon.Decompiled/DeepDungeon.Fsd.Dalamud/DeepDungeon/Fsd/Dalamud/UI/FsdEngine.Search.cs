using System;
using Dalamud.Bindings.ImGui;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string _searchQuery = "";
    private sealed record Feature(Page Page, string Zh, string En, string Keywords)
    {
        public readonly string Traditional = L10n.ToTraditional(Zh+" "+Keywords);
        public bool Matches(string query) =>
            Zh.Contains(query,StringComparison.OrdinalIgnoreCase) || En.Contains(query,StringComparison.OrdinalIgnoreCase)
            || Keywords.Contains(query,StringComparison.OrdinalIgnoreCase) || Traditional.Contains(query,StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Feature[] Features = [
        new(Page.Explore,"探索计划","Run plan","模式 迷宫 职业 死宫 天宫 U宫 妖宫 死者宫殿 天之御柱 正统优雷卡 朝圣交错路 死灵术士 登顶 练级 组队 挖宝 陶片 接手 necromancer summit leveling party"),
        new(Page.Explore,"循环探索","Repeat","暂停 继续 启动 停止 日志 战绩 收获统计 历史 探索记录 导出 CSV 效率 start stop pause history stats logs"),
        new(Page.Map,"楼层地图与特殊道具","Deep dungeon map and items","房间 地图 手动 道具 魔石 魔陶器 map items"),
        new(Page.Treasure,"埋藏的宝藏","Accursed Hoard","盲踩 隐藏宝藏 感知宝藏 挖宝 直觉 intuition"),
        new(Page.Treasure,"宝箱选择","Coffers","金箱 银箱 铜箱 开箱 chest"),
        new(Page.Treasure,"开箱交互","Interaction","开箱 交互 重试 retry"),
        new(Page.Treasure,"探索结算","Run summary","结算面板 战绩 统计 记录 stats"),
        new(Page.Treasure,"固定队协作","Fixed party","组队 队员 队长 实时状态 面板 集合 team"),
        new(Page.Treasure,"聚魔装备兑换","Aetherpool exchange","聚魔柄 强化 保留 自动兑换 grip"),
        new(Page.Assist,"恢复药剂","Potions","回血 恢复药 预设 库存 预警 阈值 复活 不死鸟 血量 藥水 healing preset"),
        new(Page.Assist,"探索策略","Run strategy","魔陶器 原型 保留 优先级 使用条件 自动使用 传送门 魔香 魔石 亚灵体 增加宝箱 改变敌人 解除诅咒 提高掉落 形态变化 Witching 感知宝藏 怪物名单 黑名单 白名单 预设 分享 导入 导出 魔法效果解除 强化攻击 强化防御 全景 咒印解除 大漩涡 缓速 恐慌装甲 减少敌人 重生 preset pomander serenity magicite incense demiclone blacklist whitelist"),
        new(Page.Assist,"自动进食","Food","食物 自动吃食物 吃饭 eat meal"),
        new(Page.Assist,"移动辅助","Movement","分宫 四宫 冲刺 跳过状态 防击退 强制移动 防擊退 強制移動 提高移动速度 加速 移速 sprint knockback speed"),
        new(Page.Settings,"界面主题","Theme","随机 固定主题 切换语言 简体中文 繁体中文 英语 英文 語言 語系 介面 language english"),
        new(Page.Settings,"桌面悬浮窗","Desktop overlay","后台 窗口 透明 穿透 置顶 迷你状态条 mini background"),
        new(Page.Settings,"高度偏移","Height offset","自动偏移 灵活动态偏移 遁地 热键 快捷键 y axis hotkey"),
        new(Page.Settings,"地图设置","Map settings","内建 详细地图 底图 palantir"),
        new(Page.Settings,"快捷指令","Commands","命令 ddh"),
        new(Page.Settings,"消息提醒","Notifications","声音 提示音 闪烁 提醒测试 sound"),
        new(Page.Settings,"远程消息提醒","Remote notifications","微信 推送 密钥 discord webhook PushPlus Server酱 指定楼层 重生 测试消息 通知 push"),
        new(Page.Help,"深宫引路人","Deep Dungeon Helper","说明 反馈 社区 Discord"),
        new(Page.Help,"探索配套","Companion plugins","自动输出 导航 Navex vnavmesh Palantir ACR AEAssist4 RSR")
    ];

    internal static bool SearchContains(string query, string title) =>
        Array.Exists(Features,x=>x.Zh==title && x.Matches(query));

    private void DrawFeatureSearch()
    {
        float width = ImGui.GetContentRegionAvail().X;
        float field = Math.Clamp(width*0.32f,Em*8,Em*17);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(L10n.Text("需要的功能请先搜索，搜索不到再提反馈。","Search first. If you can’t find it, send feedback."));
        if (ImGui.GetItemRectSize().X + field + Em < width) ImGui.SameLine(ImGui.GetCursorPosX()+width-field);
        ImGui.SetNextItemWidth(-1);
        bool enter = ImGui.InputTextWithHint("##ddhSearch",L10n.Text("搜索功能…","Search features…"),ref _searchQuery,96, ImGuiInputTextFlags.EnterReturnsTrue);
        string query = _searchQuery.Trim();
        if (query.Length == 0) return;
        int results = 0;
        foreach (var item in Features)
        {
            if (!item.Matches(query)) continue;
            string label = L10n.Text(item.Zh,item.En);
            if (ImGui.Selectable(Pages[(int)item.Page]+"   ·   "+label) || enter)
            {
                _guidePage = item.Page;
                ScrollToSection = label;
                _searchQuery = "";
                return;
            }
            if (++results==5) break;
        }
        if (results == 0) ImGui.TextDisabled(L10n.Text("未找到功能，请缩短关键词。","No match. Try a shorter term."));
    }
}
