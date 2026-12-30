global using L10n = global::DeepDungeon.Fsd.Runtime.DdhLanguage;
using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeepDungeon.Fsd.Runtime;

public enum UiLanguage { Simplified, Traditional, English }

// Display only. Game data, IPC keys and stored values are independent of UI language.
public static class DdhLanguage
{
    private static volatile UiLanguage _current;
    public static UiLanguage Current => _current;
    public static bool English
    {
        get => Current == UiLanguage.English;
        set => _current = value ? UiLanguage.English : UiLanguage.Simplified;
    }
    public static bool Traditional => Current == UiLanguage.Traditional;

    public static void Load(FsdSettings settings) =>
        _current = settings.UseTraditionalChineseUi ? UiLanguage.Traditional :
            settings.UseEnglishUi ? UiLanguage.English : UiLanguage.Simplified;

    public static void Select(FsdSettings settings, UiLanguage language)
    {
        settings.UseEnglishUi = language == UiLanguage.English;
        settings.UseTraditionalChineseUi = language == UiLanguage.Traditional;
        Load(settings);
    }

    public static string Text(string chinese, string english) => English ? english : Chinese(chinese);

    // Cache repeated captions, not an unbounded history of per-frame counters.
    private static readonly ConcurrentDictionary<string,string> Captions = new(StringComparer.Ordinal);
    private static int _captionCount;
    private static readonly ConditionalWeakTable<string[],string[]> Lists = new();

    public static string[] Labels(string[] chinese, string[] english) =>
        English ? english : Traditional ? Lists.GetValue(chinese, static a => Array.ConvertAll(a, ToTraditional)) : chinese;

    public static string Chinese(string value)
    {
        if (!Traditional || string.IsNullOrEmpty(value)) return value;
        if (Captions.TryGetValue(value, out var label)) return label;
        var result = ToTraditional(value);
        if (value.Length <= 512 && _captionCount < 2048 && Captions.TryAdd(value, result))
            System.Threading.Interlocked.Increment(ref _captionCount);
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe int LCMapStringEx(string locale, uint flags, string source, int count,
        char* output, int capacity, nint version, nint reserved, nint sortHandle);

    // Convert the caption only. Preserve ImGui IDs (including translated window titles).
    public static unsafe string ToTraditional(string value)
    {
        if (string.IsNullOrEmpty(value) || !OperatingSystem.IsWindows()) return value;
        int id = value.IndexOf("##", StringComparison.Ordinal);
        int length = id < 0 ? value.Length : id;
        if (length == 0 || !value.AsSpan(0, length).ContainsAnyInRange('㐀', '鿿')) return value;
        const uint traditionalChinese = 0x04000000;
        Span<char> buffer = length <= 512 ? stackalloc char[length] : new char[length];
        fixed (char* output = buffer)
        {
            if (LCMapStringEx("zh-TW", traditionalChinese, value, length, output, length, 0, 0, 0) != length)
                return value;
        }
        // Windows maps characters individually. Resolve common ambiguities and local UI terminology.
        var s = new string(buffer)
            .Replace("朝圣交錯路","朝聖巡禮路").Replace("朝聖交錯路","朝聖巡禮路").Replace("戰斗", "戰鬥").Replace("后", "後").Replace("剩余", "剩餘").Replace("重復", "重複")
            .Replace("准備", "準備").Replace("准確", "準確").Replace("并", "並")
            .Replace("設置", "設定").Replace("默認", "預設").Replace("自定義", "自訂").Replace("界面", "介面")
            .Replace("窗口", "視窗").Replace("鼠標", "滑鼠").Replace("點擊", "點選")
            .Replace("服務器", "伺服器").Replace("文件夾", "資料夾")
            .Replace("文件", "檔案").Replace("剪貼板", "剪貼簿").Replace("導入", "匯入").Replace("導出", "匯出")
            .Replace("日志", "日誌").Replace("信息", "資訊").Replace("消息", "訊息").Replace("加載", "載入")
            .Replace("優先級", "優先順序").Replace("後臺", "背景")
            .Replace("熱鍵", "快速鍵").Replace("錄制", "錄製").Replace("復制", "複製").Replace("復雜", "複雜")
            .Replace("遠程通知", "遠端通知").Replace("遠程訊息", "遠端訊息").Replace("網絡", "網路")
            .Replace("保存", "儲存").Replace("反饋", "回報").Replace("實時", "即時")
            .Replace("視頻", "影片").Replace("數據", "資料").Replace("屏幕", "螢幕").Replace("隊伍里", "隊伍裡");
        return id < 0 ? s : s + value[id..];
    }
}
