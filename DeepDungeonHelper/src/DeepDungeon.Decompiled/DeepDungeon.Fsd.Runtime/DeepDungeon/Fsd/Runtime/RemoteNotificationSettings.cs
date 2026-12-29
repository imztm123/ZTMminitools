namespace DeepDungeon.Fsd.Runtime;

public enum RemoteChannel { PushPlus, ServerChan, Discord }

// Only preferences belong in plugin configuration. The credential lives in Windows.
public sealed class RemoteNotificationSettings
{
	public bool Enabled { get; set; }
	public RemoteChannel Channel { get; set; }
	public bool ErrorStop { get; set; } = true;
	public bool Completed { get; set; } = true;
	public bool Death { get; set; }
	public bool EachLoop { get; set; }
	public bool SummitReached { get; set; } = true;
	public bool RaiseTriggered { get; set; }
	public bool ApproachingFloor { get; set; }
	public int AlertFloor { get; set; } = 80;
	public bool Periodic { get; set; }
	public int Minutes { get; set; } = 60;
}
