using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud;

public static class WorldDrawHelper
{
	public static void DrawWorldLine(Vector3 start, Vector3 end, uint color, float thickness = 2f)
	{
		if (TryClipWorldLineToScreen(start, end, out var screenA, out var screenB))
		{
			ImGui.GetBackgroundDrawList().AddLine(screenA, screenB, color, thickness);
		}
	}

	public static void DrawWorldCircle(Vector3 center, float radius, uint color, int segments = 8, float thickness = 2f)
	{
		Vector3 end = center + new Vector3(0f, 0f, radius);
		for (int i = 1; i <= segments; i++)
		{
			float x = (float)i * 2f * (float)Math.PI / (float)segments;
			Vector3 vector = center + radius * new Vector3(MathF.Sin(x), 0f, MathF.Cos(x));
			DrawWorldLine(vector, end, color, thickness);
			end = vector;
		}
	}

	public static void DrawWorldText(Vector3 pos, uint color, string text)
	{
		if (Service.GameGui.WorldToScreen(pos, out var screenPos))
		{
			ImGui.GetBackgroundDrawList().AddText(ImGui.GetFont(), 32f, screenPos, color, text);
		}
	}

	public static void DrawWorldFilledCircle(Vector3 center, float worldRadius, uint color, int segments = 24)
	{
		Span<Vector2> span = stackalloc Vector2[segments];
		for (int i = 0; i < segments; i++)
		{
			float x = (float)i * 2f * (float)Math.PI / (float)segments;
			Vector3 worldPos = center + worldRadius * new Vector3(MathF.Sin(x), 0f, MathF.Cos(x));
			if (!Service.GameGui.WorldToScreen(worldPos, out span[i]))
			{
				return;
			}
		}
		ImDrawListPtr backgroundDrawList = ImGui.GetBackgroundDrawList();
		for (int j = 1; j < segments - 1; j++)
		{
			backgroundDrawList.AddTriangleFilled(span[0], span[j], span[j + 1], color);
		}
	}

	public static void DrawWorldTriangleFilled(Vector3 a, Vector3 b, Vector3 c, uint color)
	{
		DrawWorldTriangleFilled(ImGui.GetBackgroundDrawList(), Service.GameGui, a, b, c, color);
	}

	public static void DrawWorldTriangleFilled(ImDrawListPtr draw, IGameGui gameGui, Vector3 a, Vector3 b, Vector3 c, uint color)
	{
		Span<Vector3> span = stackalloc Vector3[4];
		int num = 0;
		Span<Vector3> span2 = stackalloc Vector3[3] { a, b, c };
		for (int i = 0; i < 3; i++)
		{
			Vector3 vector = span2[i];
			Vector3 vector2 = span2[(i + 1) % 3];
			bool flag = TryProjectWorld(gameGui, vector, out var screen);
			bool flag2 = TryProjectWorld(gameGui, vector2, out screen);
			if (flag)
			{
				span[num++] = vector;
			}
			if (flag == flag2 || num >= span.Length)
			{
				continue;
			}
			Vector3 vector3 = (flag ? vector2 : vector);
			Vector3 vector4 = (flag ? vector : vector2);
			Vector3 vector5 = vector4;
			for (int j = 0; j < 16; j++)
			{
				Vector3 vector6 = (vector3 + vector4) * 0.5f;
				if (TryProjectWorld(gameGui, vector6, out screen))
				{
					vector5 = vector6;
					vector4 = vector6;
				}
				else
				{
					vector3 = vector6;
				}
			}
			span[num++] = vector5;
		}
		if (num < 3)
		{
			return;
		}
		Span<Vector2> span3 = stackalloc Vector2[4];
		for (int k = 0; k < num; k++)
		{
			if (!TryProjectWorld(gameGui, span[k], out span3[k]))
			{
				return;
			}
		}
		for (int l = 1; l < num - 1; l++)
		{
			draw.AddTriangleFilled(span3[0], span3[l], span3[l + 1], color);
		}
	}

	public static bool TryClipWorldLineToScreen(Vector3 a, Vector3 b, out Vector2 screenA, out Vector2 screenB)
	{
		return TryClipWorldLineToScreen(Service.GameGui, a, b, out screenA, out screenB);
	}

	public static bool TryClipWorldLineToScreen(IGameGui gameGui, Vector3 a, Vector3 b, out Vector2 screenA, out Vector2 screenB)
	{
		try
		{
			bool flag = TryProjectWorld(gameGui, a, out var screen);
			bool flag2 = TryProjectWorld(gameGui, b, out var screen2);
			if (flag & flag2)
			{
				screenA = screen;
				screenB = screen2;
				return true;
			}
			if (!flag && !flag2)
			{
				screenA = default;
				screenB = default;
				return false;
			}
			Vector2 screen4;
			if (flag)
			{
				if (FindClippedScreenPoint(gameGui, b, a, out var screen3))
				{
					screenA = screen;
					screenB = screen3;
					return true;
				}
			}
			else if (FindClippedScreenPoint(gameGui, a, b, out screen4))
			{
				screenA = screen4;
				screenB = screen2;
				return true;
			}
		}
		catch
		{
		}
		screenA = default;
		screenB = default;
		return false;
	}

	private static bool TryProjectWorld(IGameGui gameGui, Vector3 pos, out Vector2 screen)
	{
		if (gameGui.WorldToScreen(pos, out screen, out var _) && float.IsFinite(screen.X) && float.IsFinite(screen.Y))
		{
			return true;
		}
		screen = default;
		return false;
	}

	public static bool DrawWorldLabel(ImDrawListPtr drawList, Vector3 worldPos, string text, uint textColor, uint bgColor, uint borderColor = 0u, float anchorY = 0.5f, float rounding = 0f, Vector2? padding = null)
	{
		if (!Service.GameGui.WorldToScreen(worldPos, out var screenPos))
		{
			return false;
		}
		Vector2 vector = ImGui.CalcTextSize(text);
		Vector2 vector2 = new Vector2(screenPos.X - vector.X / 2f, screenPos.Y - vector.Y * anchorY);
		Vector2 vector3 = padding ?? new Vector2(6f, 4f);
		Vector2 pMin = vector2 - vector3;
		Vector2 pMax = vector2 + vector + vector3;
		drawList.AddRectFilled(pMin, pMax, bgColor, rounding);
		if (borderColor != 0)
		{
			drawList.AddRect(pMin, pMax, borderColor, rounding);
		}
		drawList.AddText(vector2, textColor, text);
		return true;
	}

	private static bool FindClippedScreenPoint(IGameGui gameGui, Vector3 behind, Vector3 front, out Vector2 screen)
	{
		screen = default;
		try
		{
			if (!TryProjectWorld(gameGui, front, out var screen2))
			{
				return false;
			}
			Vector3 vector = behind;
			Vector3 vector2 = front;
			Vector2 vector3 = screen2;
			for (int i = 0; i < 16; i++)
			{
				Vector3 vector4 = new Vector3((vector.X + vector2.X) * 0.5f, (vector.Y + vector2.Y) * 0.5f, (vector.Z + vector2.Z) * 0.5f);
				if (TryProjectWorld(gameGui, vector4, out var screen3))
				{
					vector3 = screen3;
					vector2 = vector4;
				}
				else
				{
					vector = vector4;
				}
			}
			screen = vector3;
			return true;
		}
		catch
		{
			return false;
		}
	}
}
