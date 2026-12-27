global using L10n = global::DeepDungeon.Fsd.Runtime.DdhLanguage;

namespace DeepDungeon.Fsd.Runtime;

// UI only. Game data, IPC keys and stored values must remain independent of display language.
public static class DdhLanguage
{
	public static volatile bool English;
	public static string Text(string chinese, string english) => English ? english : chinese;
}
