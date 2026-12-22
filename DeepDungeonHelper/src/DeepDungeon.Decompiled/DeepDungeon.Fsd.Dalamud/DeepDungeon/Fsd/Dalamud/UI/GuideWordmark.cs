using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

// Deep Dungeon Helper. Pixel outlines are built once, independent of installed fonts.
internal static class GuideWordmark
{
	private readonly record struct Strip(int X, int Y, int Length, uint Color);
	private static readonly List<Strip> Strips = new();
	private static readonly int Width;

	static GuideWordmark()
	{
		var pixels = new bool[192, 22];
		int pen = 3;
		foreach (char letter in "Deep Dungeon Helper")
		{
			if (letter == ' ') { pen += 3; continue; }
			(string rows, int y) = letter switch
			{
				'D' => ("10000000000/11111111100/01101100110/00011100011/00111100011/01101100011/00101100011/00101100011/00101100011/00101100011/01101100110/11111111100/10000111000", 3),
				'H' => ("01111000111/11011000110/00011000110/00011000110/00111000110/01111111110/00011000110/00011000110/00011000110/00011000110/11011000110/01110000111/00100000010", 3),
				'e' => ("001100/011110/110011/110110/111100/110000/110010/011100/001000", 7),
				'p' => ("1001100/1111110/0110011/0110011/0110011/0110011/0110110/0111100/0110000/0110000/1111000/0100000", 7),
				'u' => ("0100010/1110111/1100011/1100011/1100011/1100011/1100111/0111011/0010001", 7),
				'n' => ("1001100/1111110/0110011/0110011/0110011/0110011/0110011/1111011/0100001", 7),
				'g' => ("0011010/0111111/1100011/1100011/1100011/1100011/0111111/0011011/0000011/0100011/1111110/0011100", 7),
				'o' => ("0011000/0111110/1100011/1100011/1100011/1100011/1100011/0111110/0001100", 7),
				'l' => ("0011/0110/0110/0110/0110/0110/0110/0110/0110/0110/0110/1111/0100", 3),
				'r' => ("100110/111111/011010/011000/011000/011000/011000/111100/010000", 7),
				_ => throw new InvalidOperationException()
			};
			foreach (var row in rows.Split('/'))
			{
				for (int i = 0; i < row.Length; i++) pixels[pen + i, y] = row[i] == '1';
				y++;
			}
			pen += rows.IndexOf('/') + 1;
		}
		Width = pen + 2;
		uint Shade(int x, int y)
		{
			if (pixels[x, y])
			{
				if (!pixels[x, y - 1]) return 0xffa5f5ff;
				if (!pixels[x, y + 1]) return 0xff1965c0;
				return y < 9 ? 0xff4cdfff : y < 13 ? 0xff2bbcff : 0xff2695ef;
			}
			for (int i = -2; i <= 2; i++)
				for (int j = -3; j <= 2; j++)
					if (x + i >= 0 && y + j >= 0 && y + j < 22 && pixels[x + i, y + j])
						return j < -2 ? 0xff100a14 : 0xff241326;
			return 0;
		}
		for (int y = 0; y < 22; y++)
			for (int x = 0; x < Width;)
			{
				uint color = Shade(x, y);
				int start = x++;
				while (x < Width && Shade(x, y) == color) x++;
				if (color != 0) Strips.Add(new Strip(start, y, x - start, color));
			}
	}

	internal static void Draw()
	{
		float available = ImGui.GetContentRegionAvail().X;
		float scale = Math.Min(available * .75f / Width, ImGui.GetFontSize() * .157f);
		var origin = ImGui.GetCursorScreenPos() + new Vector2((available - Width * scale) / 2, 0);
		var dl = ImGui.GetWindowDrawList();
		foreach (var s in Strips)
		{
			var p = origin + new Vector2(s.X, s.Y) * scale;
			dl.AddRectFilled(p, p + new Vector2(s.Length, 1) * scale, s.Color);
		}
		ImGui.Dummy(new Vector2(available, 21 * scale));
	}
}
