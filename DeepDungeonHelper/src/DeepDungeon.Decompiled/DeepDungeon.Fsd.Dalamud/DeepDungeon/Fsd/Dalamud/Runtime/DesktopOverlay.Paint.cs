#nullable enable
using System;
using System.Runtime.InteropServices;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class DesktopOverlay
{
	private readonly record struct Palette(int Outline, int Header, int Body, int Footer,
		int Text, int Label, int Accent, int Divider, int Error);

	private void Paint(nint target, DesktopFrame f)
	{
		nint dc = CreateCompatibleDC(target);
		if (dc == 0) return;
		nint bitmap = CreateCompatibleBitmap(target, W, H);
		if (bitmap == 0) { DeleteDC(dc); return; }
		nint old = SelectObject(dc, bitmap);
		try
		{
			Render(dc, f);
			BitBlt(target, 0, 0, W, H, dc, 0, 0, 0x00CC0020);
		}
		finally
		{
			SelectObject(dc, old);
			DeleteObject(bitmap);
			DeleteDC(dc);
		}
	}

	private void Render(nint dc, DesktopFrame f)
	{
		bool block = f.Theme == GuideTheme.BlockId, wild = f.Theme == GuideTheme.PaperId;
		Palette c = block ? new(0x242921,0xC3CBC1,0xDEE2D8,0xC8CEC2,0x172019,0x394439,0x225720,0x899285,0x951A15)
			: wild ? new(0x8B7659,0x332D28,0x201E1B,0x28231F,0xF1E9D8,0xCDC4B2,0xF8D593,0x665B4F,0xFFA68A)
			: new(0xB8A274,0x2D3155,0x181C35,0x242844,0xFFF8E6,0xC5CBE4,0xFFDC84,0x485071,0xFF8279);
		static uint Color(int rgb) => (uint)((rgb >> 16) | (rgb & 0xff00) | ((rgb & 255) << 16));
		void Box(int x, int y, int width, int height, int rgb)
		{
			var rect = new Rect(Scale(x), Scale(y), Scale(x + width), Scale(y + height));
			SetDCBrushColor(dc, Color(rgb));
			FillRect(dc, ref rect, GetStockObject(18)); // DC_BRUSH
		}
		void Text(string value, int x, int y, int width, int height, int size, int color, int align = 0, bool bold = false)
		{
			var rect = new Rect(Scale(x), Scale(y), Scale(x + width), Scale(y + height));
			var font = CreateFontW(-Scale(size), 0, 0, 0, bold ? 700 : 400, 0, 0, 0, 1, 0, 0, 4, 0, "Microsoft YaHei UI");
			if (font == 0) return;
			var prev = SelectObject(dc, font);
			try
			{
				SetTextColor(dc, Color(color));
				// Fit localized names before allowing ellipsis. Do not resize
				// the draggable window or change its saved desktop position.
				Rect bounds = rect;
				DrawTextW(dc, value, -1, ref bounds, 0x20 | 0x400 | 0x800);
				int measured = bounds.Right - bounds.Left;
				if (measured > rect.Right-rect.Left && size > 11)
				{
					int smaller = Math.Max(11, size * (rect.Right-rect.Left) / measured);
					var fitted = CreateFontW(-Scale(smaller),0,0,0,bold?700:400,0,0,0,1,0,0,4,0,"Microsoft YaHei UI");
					if (fitted!=0)
					{
						SelectObject(dc,fitted);
						DeleteObject(font);
						font=fitted;
					}
				}
				DrawTextW(dc, value, -1, ref rect, (uint)(0x8024 | 0x800 | align)); // ellipsis, single line, vertically centered
			}
			finally { SelectObject(dc, prev); DeleteObject(font); }
		}
		SetBkMode(dc, 1);
		int h = f.Height;
		Box(0, 0, Width, h, c.Outline);
		Box(2, 2, Width - 4, h - 4, c.Body);
		Box(2, 2, Width - 4, 30, c.Header);
		Box(2, 32, Width - 4, 1, c.Divider);
		if (block)
		{
			Box(2, 2, Width - 4, 2, 0xF3F5E9);
			Box(2, 2, 2, h - 4, 0xF3F5E9);
			Box(Width-4, 4, 2, h-6, c.Divider);
			Box(4, h-4, Width-8, 2, c.Divider);
		}
		else if (wild)
		{
			for (int x = 6; x < Width - 6; x += 5)
			{
				int d = x * 17 % 3;
				Box(x, 2, 1, 2+d, c.Divider);
				Box(x, 31+d, 5, 1, c.Outline);
				Box(x, h-3-d, 3, d+1, c.Outline);
			}
		}
		if (f.Panel != null)
		{
            // Draw each riser separately so the steps remain visible at 1x DPI.
            int stone = block ? 0x47768a : 0xa0c2d2;
            for (int i=0; i<3; i++)
            {
                int x=9+i*7, y=21-i*5;
                Box(x,y,9,28-y,0x191818);
                Box(x+1,y+1,6,26-y,stone);
                Box(x+1,y+1,6,2,0xfff5dc);
            }
            Box(23,3,2,10,0x1b1514);
            Box(25,3,9,7,0x1b1514);
            Box(25,4,8,2,0xe65142);
            Box(25,6,5,1,0xe65142);
            Box(25,7,7,2,0xce382a);
		}
		else
		{
			// Small brass-bound chest, drawn at the monitor's DPI.
			const int ink = 0x281C17;
			int metal = wild ? 0xE9C78B : 0xFFD77A;
			Box(11, 9, 21, 17, ink);
			Box(13, 11, 17, 13, wild ? 0x9B582A : block ? 0x9C591E : 0x7561A7);
			Box(13, 11, 17, 2, metal);
			Box(15, 13, 2, 11, metal);
			Box(26, 13, 2, 11, metal);
			Box(11, 16, 21, 2, ink);
			Box(19, 15, 5, 6, ink);
			Box(20, 16, 3, 4, metal);
			if (!block && !wild) { Box(32, 5, 1, 7, metal); Box(29, 8, 7, 1, metal); }
		}
		Text(f.Area, 42, 2, 147, 30, 14, c.Text, 0, true);
		Text(_stale ? L10n.Text("数据暂停刷新", "Refresh paused") : f.Status, 189, 2, 135, 30, 13, _stale || f.Error ? c.Error : c.Accent, 2, true);

        if (f.Panel is { } p)
        {
            Text(L10n.Text("怪物重生 ","Respawn ")+p.Respawn,12,36,152,21,13,c.Text);
            Text(L10n.Text("仇恨 ","Aggro ")+p.Aggro,170,36,150,21,13,c.Text,2);
            Text(L10n.Text("陷阱 ","Traps ")+p.Traps,12,57,124,20,13,c.Text);
            Text(L10n.Text("传送门 ","Passage ")+p.Passage,136,57,184,20,13,p.Open ? c.Accent : c.Text,2);
            Box(10,81,Width-20,1,c.Divider);
            Text(L10n.Text("楼层计时","Floor times"),12,85,180,20,13,c.Accent,0,true);
            Text(L10n.Text("本层生效","Floor effects"),218,85,107,20,13,c.Accent,0,true);
            for (int i=0;i<10;i++)
            {
                int x=12+i/5*99, y=106+i%5*21;
                if (p.IsCurrent(i))
                {
                    Box(x-4,y,94,20,c.Header);
                    Box(x-4,y,block?3:2,20,c.Accent);
                }
                Text(p.TimeAt(i),x+2,y,90,21,13,p.IsCurrent(i)?c.Accent:c.Text,0,p.IsCurrent(i));
            }
            Box(209,90,1,120,c.Divider);
            for (int i=0;i<6;i++)
                Text((p.Enabled(i)?"+ ":"– ")+p.Effects[i],218,105+i*18,110,18,12,p.Enabled(i)?c.Accent:c.Label,0,p.Enabled(i));
            return;
        }

		void Metric(int x, string caption, int value)
		{
			Text(caption, x, 38, 104, 17, 12, c.Label, 1);
			Text(value.ToString(), x, 53, 104, 25, 19, c.Accent, 1, true);
		}
		Metric(5, L10n.Text("获得宝藏", "Hoards"), f.Found);
		Metric(116, L10n.Text("跳过宝藏", "Skipped"), f.Skipped);
		Metric(227, L10n.Text("完成循环", "Loops"), f.Loops);
		Box(112, 43, 1, 28, c.Divider);
		Box(223, 43, 1, 28, c.Divider);
		if (f.ShowTime || f.ShowRate)
		{
			Box(4, 81, Width - 8, 1, c.Divider);
			Box(4, 82, Width - 8, 26, c.Footer);
			bool both = f.ShowTime && f.ShowRate;
			if (f.ShowTime) Text(L10n.Text("有效时长  ", "Time  ") + f.Duration, 13, 82, both ? 155 : 310, 26, 13, c.Text, both ? 0 : 1);
			if (f.ShowRate) Text(L10n.Text("效率  ", "Rate  ") + f.Rate + L10n.Text(" 个/小时", " / hour"), both ? 168 : 13, 82, both ? 155 : 310, 26, 13, c.Text, both ? 2 : 1);
		}
	}

	private const string Gdi = "gdi32.dll";
	[DllImport(Gdi)] private static extern nint CreateCompatibleDC(nint hdc);
	[DllImport(Gdi)] private static extern nint CreateCompatibleBitmap(nint hdc, int w, int h);
	[DllImport(Gdi)] private static extern nint SelectObject(nint hdc, nint value);
	[DllImport(Gdi)] private static extern nint GetStockObject(int index);
	[DllImport(Gdi)] private static extern bool DeleteObject(nint value);
	[DllImport(Gdi)] private static extern bool DeleteDC(nint hdc);
	[DllImport(Gdi)] private static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int srcX, int srcY, uint rop);
	[DllImport(Gdi)] private static extern int SetBkMode(nint hdc, int mode);
	[DllImport(Gdi)] private static extern uint SetTextColor(nint hdc, uint color);
	[DllImport(Gdi)] private static extern uint SetDCBrushColor(nint hdc, uint color);
	[DllImport(Gdi, CharSet = CharSet.Unicode)] private static extern nint CreateFontW(int height, int width, int angle, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint family, string name);
	[DllImport(User)] private static extern int FillRect(nint hdc, ref Rect rect, nint brush);
	[DllImport(User, CharSet = CharSet.Unicode)] private static extern int DrawTextW(nint hdc, string text, int length, ref Rect rect, uint format);
}
