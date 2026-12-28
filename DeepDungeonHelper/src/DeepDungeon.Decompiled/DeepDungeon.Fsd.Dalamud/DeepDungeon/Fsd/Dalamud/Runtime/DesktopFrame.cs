#nullable enable
using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// No game objects, ImGui handles or mutable settings cross the window thread boundary.
internal sealed record DesktopFrame(
	long Updated, long PreviewUntil, long ErrorUntil, bool LoggedIn, bool Active,
	bool BackgroundOnly, bool RunningOnly, bool ClickThrough, bool ShowTime, bool ShowRate,
	int Opacity, int? X, int? Y, int Reset, string Theme, string Area, string Status,
	bool Error, int Found, int Skipped, int Loops, string Duration, string Rate)
{
	internal bool Visible(long now, bool foreground) => LoggedIn && (now < PreviewUntil ||
		((!BackgroundOnly || !foreground) && (!RunningOnly || Active || (Error && now < ErrorUntil))));
	internal bool Stale(long now) => Active && now - Updated >= 5000;
	internal FloorPanel? Panel { get; init; }
	internal int Height => Panel != null ? 224 : ShowTime || ShowRate ? 112 : 82;
}

internal sealed record DesktopPoint(int X, int Y)
{
	internal DesktopPoint Fit(int left, int top, int right, int bottom, int width, int height) =>
		new(Math.Clamp(X, left, Math.Max(left, right - width)), Math.Clamp(Y, top, Math.Max(top, bottom - height)));
}
