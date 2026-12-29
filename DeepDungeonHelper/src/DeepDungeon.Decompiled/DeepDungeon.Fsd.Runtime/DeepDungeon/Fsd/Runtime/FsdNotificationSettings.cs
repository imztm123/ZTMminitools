// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
namespace DeepDungeon.Fsd.Runtime;

public sealed class FsdNotificationSettings
{
	public RemoteNotificationSettings Remote { get; set; } = new();

	public bool LocalCommunityNotice { get; set; } = true;

	public bool PlaySound { get; set; }

	public bool FlashTaskbarInBackground { get; set; }

	public bool NotifyOnErrorStop { get; set; } = true;

	public bool NotifyOnAllLoopsCompleted { get; set; } = true;

	public bool NotifyOnPlayerDeath { get; set; }
}
