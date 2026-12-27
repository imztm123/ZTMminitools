using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private unsafe void DrawPomanderMagicitePanel(InstanceContentDeepDungeon* deepDungeon, float scale)
	{
		try
		{
			if (deepDungeon == null)
			{
				ImGui.TextDisabled(L10n.Text("尚未读取深层迷宫数据。", "Waiting for deep dungeon data."));
				return;
			}
			if (DutyTransitionUtil.IsBetweenAreas())
			{
				ImGui.TextColored(GuideTheme.WarningText, L10n.Text("楼层切换中，等待资料更新…", "Changing floors, waiting for data…"));
				return;
			}
			float globalScale = scale;
			float num = 30f * globalScale;
			float num2 = 4f * globalScale;
			float cellSize = num + num2;
			float circlePadding = 2f * globalScale;
			PomanderVisual[] pomanderVisuals = GetPomanderVisuals(deepDungeon->DeepDungeonId);
			DrawPomanderGrid(deepDungeon, pomanderVisuals, 3, 6, cellSize, circlePadding);
			DrawMagiciteRow(deepDungeon, cellSize, circlePadding);
		}
		catch (Exception ex)
		{
			Vector4 col = GuideTheme.ErrorText;
			ImU8String text = new ImU8String(8, 1);
			text.AppendLiteral(L10n.Text("道具面板错误: ", "Item panel error: "));
			text.AppendFormatted(ex.Message);
			ImGui.TextColored(in col, text);
		}
	}

	private unsafe void DrawPomanderGrid(InstanceContentDeepDungeon* deepDungeon, PomanderVisual[] visuals, int rows, int columns, float cellSize, float circlePadding)
	{
		ImDrawListPtr windowDrawList = ImGui.GetWindowDrawList();
		Span<InstanceContentDeepDungeon.DeepDungeonItemInfo> items = deepDungeon->Items;
		Vector2 cursorPos = ImGui.GetCursorPos();
		ImGui.PushID("pomander-grid");
		for (int i = 0; i < rows; i++)
		{
			for (int j = 0; j < columns; j++)
			{
				int num = i * columns + j;
				ImGui.SetCursorPos(new Vector2(cursorPos.X + (float)j * cellSize, cursorPos.Y + (float)i * cellSize));
				if (num >= visuals.Length || !visuals[num].IsValid)
				{
					ImGui.Dummy(new Vector2(cellSize, cellSize));
					continue;
				}
				ImU8String strId = new ImU8String(5, 1);
				strId.AppendLiteral("slot_");
				strId.AppendFormatted(num);
				ImGui.InvisibleButton(strId, new Vector2(cellSize, cellSize));
				Vector2 itemRectMin = ImGui.GetItemRectMin();
				Vector2 itemRectMax = ImGui.GetItemRectMax();
				Vector2 vector = (itemRectMin + itemRectMax) * 0.5f;
				float num2 = (MathF.Min(itemRectMax.X - itemRectMin.X, itemRectMax.Y - itemRectMin.Y) - circlePadding * 2f) * 0.5f;
				bool flag = num < items.Length;
				InstanceContentDeepDungeon.DeepDungeonItemInfo deepDungeonItemInfo = (flag ? items[num] : default(InstanceContentDeepDungeon.DeepDungeonItemInfo));
				byte b = (byte)(flag ? deepDungeonItemInfo.Count : 0);
				bool flag2 = b > 0;
				bool flag3 = flag && deepDungeonItemInfo.IsActive;
				bool flag4 = flag && deepDungeonItemInfo.IsUsable;
				bool flag5 = flag4 & flag2;
				PomanderVisual pomanderVisual = visuals[num];
				Vector4 col;
				if (flag3)
				{
					col = new Vector4(0.26f, 0.34f, 0.48f, 1f);
				}
				else
				{
					col = (flag2 ? new Vector4(0.2f, 0.24f, 0.3f, 1f) : new Vector4(0.1f, 0.11f, 0.13f, 1f));
				}
				uint colorU = ImGui.GetColorU32(col);
				uint colorU2 = ImGui.GetColorU32(flag3 ? new Vector4(0.95f, 0.85f, 0.45f, 1f) : new Vector4(0.45f, 0.48f, 0.54f, 1f));
				windowDrawList.AddCircleFilled(vector, num2, colorU, 64);
				windowDrawList.AddCircle(vector, num2, colorU2, 64, 2f * ImGuiHelpers.GlobalScale);
				uint iconId = pomanderVisual.IconId;
				ISharedImmediateTexture iconTexture = GetIconTexture(iconId);
				if (iconTexture != null && iconTexture.TryGetWrap(out IDalamudTextureWrap texture, out Exception _) && texture != null)
				{
					Vector2 vector2 = new Vector2(num2 * 1.7f);
					Vector2 pMin = vector - vector2 * 0.5f;
					Vector2 pMax = vector + vector2 * 0.5f;
					Vector4 vector3 = new Vector4(0.55f, 0.55f, 0.55f, 0.75f);
					Vector4 one = Vector4.One;
					Vector4 col2;
					if (flag2)
					{
						col2 = one;
					}
					else if (flag3)
					{
						float num3 = (float)ImGui.GetTime() % 4.5f;
						float amount;
						if (num3 < 1.5f)
						{
							amount = 1f;
						}
						else
						{
							amount = ((num3 < 3f) ? (1f - (num3 - 1.5f) / 1.5f) : ((num3 - 3f) / 1.5f));
						}
						col2 = Vector4.Lerp(vector3, one, amount);
					}
					else
					{
						col2 = vector3;
					}
					uint colorU3 = ImGui.GetColorU32(col2);
					windowDrawList.AddImage(texture.Handle, pMin, pMax, Vector2.Zero, Vector2.One, colorU3);
				}
				else
				{
					string text = BuildPomanderAbbreviation(pomanderVisual.Name);
					Vector2 vector4 = ImGui.CalcTextSize(text);
					Vector2 pos = vector - vector4 * 0.5f;
					uint colorU4 = ImGui.GetColorU32(flag2 ? Vector4.One : GuideTheme.Rgb(0xe2e5ef));
					windowDrawList.AddText(pos, colorU4, text);
				}
				if (!flag2 && !flag3)
				{
					uint colorU5 = ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.45f));
					windowDrawList.AddCircleFilled(vector, num2, colorU5, 64);
				}
				string text2 = (flag ? b.ToString() : "0");
				Vector2 vector5 = ImGui.CalcTextSize(text2);
				Vector2 pos2 = new Vector2(itemRectMax.X - vector5.X, itemRectMin.Y);
				uint colorU6 = ImGui.GetColorU32(flag2 ? GuideTheme.Ivory : GuideTheme.MutedText);
				windowDrawList.AddText(pos2, colorU6, text2);
				if (flag && ImGui.IsItemClicked(ImGuiMouseButton.Left) && flag5)
				{
					try
					{
						FsdItemExecutor.UsePomander(deepDungeon, (uint)num);
					}
					catch (Exception value)
					{
						Service.Log.Error($"[Necromancer] Failed to use pomander slot {num}: {value}");
					}
				}
				if (!ImGui.IsItemHovered())
				{
					continue;
				}
				ImGui.BeginTooltip();
				ImGui.Text(pomanderVisual.Name);
				if (flag)
				{
					ImU8String text3 = new ImU8String(4, 1);
					text3.AppendLiteral(L10n.Text("数量: ", "Count: "));
					text3.AppendFormatted(b);
					ImGui.Text(text3);
					ImU8String text4 = new ImU8String(4, 1);
					text4.AppendLiteral(L10n.Text("可用: ", "Available: "));
					text4.AppendFormatted(deepDungeonItemInfo.IsUsable ? L10n.Text("是", "Yes") : L10n.Text("否", "No"));
					ImGui.Text(text4);
					ImU8String text5 = new ImU8String(4, 1);
					text5.AppendLiteral(L10n.Text("启用: ", "Active: "));
					text5.AppendFormatted(deepDungeonItemInfo.IsActive ? L10n.Text("是", "Yes") : L10n.Text("否", "No"));
					ImGui.Text(text5);
					if (flag5)
					{
						ImGui.TextColored(GuideTheme.SuccessText, L10n.Text("点击以使用", "Click to use"));
					}
					else if (flag2 && !flag4)
					{
						ImGui.TextColored(GuideTheme.WarningText, L10n.Text("目前不可使用", "Unavailable"));
					}
				}
				else
				{
					ImGui.Text(L10n.Text("未启用", "Disabled"));
				}
				ImGui.EndTooltip();
			}
		}
		ImGui.PopID();
		ImGui.SetCursorPos(new Vector2(cursorPos.X, cursorPos.Y + (float)rows * cellSize));
	}

	private unsafe void DrawMagiciteRow(InstanceContentDeepDungeon* deepDungeon, float cellSize, float circlePadding)
	{
		ImDrawListPtr windowDrawList = ImGui.GetWindowDrawList();
		Vector2 cursorPos = ImGui.GetCursorPos();
		Span<byte> magicite = deepDungeon->Magicite;
		MagiciteVisual[] magiciteVisuals = GetMagiciteVisuals(deepDungeon->DeepDungeonId);
		ImGui.PushID("magicite-row");
		for (int i = 0; i < magicite.Length; i++)
		{
			ImGui.SetCursorPos(new Vector2(cursorPos.X + (float)i * cellSize, cursorPos.Y));
			ImU8String strId = new ImU8String(5, 1);
			strId.AppendLiteral("slot_");
			strId.AppendFormatted(i);
			ImGui.InvisibleButton(strId, new Vector2(cellSize, cellSize));
			Vector2 itemRectMin = ImGui.GetItemRectMin();
			Vector2 itemRectMax = ImGui.GetItemRectMax();
			Vector2 vector = (itemRectMin + itemRectMax) * 0.5f;
			float num = (MathF.Min(itemRectMax.X - itemRectMin.X, itemRectMax.Y - itemRectMin.Y) - circlePadding * 2f) * 0.5f;
			byte b = magicite[i];
			bool flag = b != 0;
			MagiciteVisual magiciteVisual = MagiciteVisual.Unresolved(i, 0u, "No DeepDungeon.MagiciteSlot definition is available for this item.");
			if (flag)
			{
				magiciteVisual = ((!MagiciteSlotMapping.TryGetDefinitionIndex(b, magiciteVisuals.Length, out var definitionIndex)) ? MagiciteVisual.Unresolved(i, 0u, $"Runtime magicite type {b} has no corresponding DeepDungeon.MagiciteSlot definition.") : magiciteVisuals[definitionIndex]);
			}
			bool flag2 = false;
			uint colorU = ImGui.GetColorU32(new Vector4(0.08f, 0.1f, 0.14f, 1f));
			uint colorU2 = ImGui.GetColorU32(flag ? new Vector4(0.3f, 0.85f, 0.95f, 1f) : new Vector4(0.45f, 0.45f, 0.48f, 1f));
			windowDrawList.AddCircleFilled(vector, num, colorU, 64);
			windowDrawList.AddCircle(vector, num, colorU2, 64, 2f * ImGuiHelpers.GlobalScale);
			if (flag)
			{
				ISharedImmediateTexture sharedImmediateTexture = (magiciteVisual.IsResolved ? GetIconTexture(magiciteVisual.IconId) : null);
				if (magiciteVisual.IsResolved && sharedImmediateTexture != null && sharedImmediateTexture.TryGetWrap(out IDalamudTextureWrap texture, out Exception _) && texture != null)
				{
					Vector2 vector2 = new Vector2(num * 1.7f);
					Vector2 pMin = vector - vector2 * 0.5f;
					Vector2 pMax = vector + vector2 * 0.5f;
					windowDrawList.AddImage(texture.Handle, pMin, pMax, Vector2.Zero, Vector2.One, uint.MaxValue);
					flag2 = true;
				}
				else
				{
					string text = (magiciteVisual.IsResolved ? "!" : "?");
					Vector2 vector3 = ImGui.CalcTextSize(text);
					Vector2 pos = vector - vector3 * 0.5f;
					uint colorU3 = ImGui.GetColorU32(magiciteVisual.IsResolved ? new Vector4(1f, 0.78f, 0.35f, 1f) : new Vector4(1f, 0.45f, 0.35f, 1f));
					windowDrawList.AddText(pos, colorU3, text);
				}
				if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
				{
					try
					{
						FsdItemExecutor.UseStone(deepDungeon, (uint)i);
					}
					catch (Exception value)
					{
						Service.Log.Error($"[Necromancer] Failed to use magicite slot {i}: {value}");
					}
				}
			}
			if (!ImGui.IsItemHovered())
			{
				continue;
			}
			ImGui.BeginTooltip();
			ImU8String text2 = new ImU8String(3, 1);
			text2.AppendLiteral(L10n.Text("槽位 ", "Slot "));
			text2.AppendFormatted(i + 1);
			ImGui.Text(text2);
			if (flag)
			{
				if (magiciteVisual.IsResolved)
				{
					ImGui.Text(magiciteVisual.Name);
					if (!flag2)
					{
						ImU8String text3 = new ImU8String(16, 1);
						text3.AppendLiteral(L10n.Text("原生图标无法加载（编号 ", "Cannot load game icon (ID "));
						text3.AppendFormatted(magiciteVisual.IconId);
						text3.AppendLiteral("）");
						ImGui.TextDisabled(text3);
					}
				}
				else
				{
					ImGui.TextColored(GuideTheme.ErrorText, L10n.Text("官方魔石资料无法解析", "Cannot read magicite data"));
					ImGui.TextDisabled(magiciteVisual.ResolutionError);
				}
				ImU8String text4 = new ImU8String(7, 1);
				text4.AppendLiteral(L10n.Text("类型编号：", "Type ID: "));
				text4.AppendFormatted(b);
				ImGui.Text(text4);
				if (magiciteVisual.RowId != 0)
				{
					ImU8String text5 = new ImU8String(5, 1);
					text5.AppendLiteral(L10n.Text("资料列: ", "Row: "));
					text5.AppendFormatted(magiciteVisual.RowId);
					ImGui.Text(text5);
				}
			}
			else
			{
				ImGui.Text(L10n.Text("无持有", "None"));
			}
			ImGui.EndTooltip();
		}
		ImGui.PopID();
		ImGui.SetCursorPos(new Vector2(cursorPos.X, cursorPos.Y + cellSize));
	}
}
