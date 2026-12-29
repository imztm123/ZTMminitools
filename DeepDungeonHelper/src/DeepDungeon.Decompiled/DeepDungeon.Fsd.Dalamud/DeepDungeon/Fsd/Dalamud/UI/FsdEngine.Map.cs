// Parchment theme contrast adjustment, 2026-12-26.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private unsafe void DrawDeepDungeonMiniMap(InstanceContentDeepDungeon* deepDungeon, bool showActions)
	{
		if (deepDungeon == null || DutyTransitionUtil.IsBetweenAreas())
		{
			return;
		}
		FloorMapKey? mapKey = FloorMapKey.For(deepDungeon);
		if (!mapKey.HasValue && DeepDungeonFloorClassifier.Classify(deepDungeon->DeepDungeonId, deepDungeon->Floor) != DeepDungeonFloorKind.Boss)
		{
			return;
		}
		ValidateRoomPresentationScope(deepDungeon);
		ImDrawListPtr windowDrawList = ImGui.GetWindowDrawList();
		int num = -1;
		Vector2 cursorPos = ImGui.GetCursorPos();
		Vector2 cursorScreenPos = ImGui.GetCursorScreenPos();
		float roomWidth=ImGui.GetContentRegionAvail().X;
		bool stackItems=!showActions && roomWidth<Em*24;
		float unit = showActions ? 1f : Math.Clamp((roomWidth - Em * 2) / (stackItems ? 210f : 422f), .7f, Math.Max(.7f, Em / 10f));
		Vector2 size = new Vector2(204f, 204f) * unit;
		int localPlayerRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(deepDungeon);
		ImGui.BeginGroup();
		// The map renders the first three chest markers per room in observation order.
		const int RoomCount = 25;
		const int MarkersPerRoom = 3;
		Span<byte> markerCounts = stackalloc byte[RoomCount];
		markerCounts.Clear();
		Span<byte> markers = stackalloc byte[RoomCount * MarkersPerRoom];
		Span<InstanceContentDeepDungeon.DeepDungeonChestInfo> chests = deepDungeon->Chests;
		for (int j = 0; j < chests.Length; j++)
		{
			sbyte roomIndex = chests[j].RoomIndex;
			if (roomIndex >= 0 && roomIndex < RoomCount && markerCounts[roomIndex] < MarkersPerRoom)
			{
				markers[roomIndex * MarkersPerRoom + markerCounts[roomIndex]] = chests[j].ChestType;
				markerCounts[roomIndex]++;
			}
		}
		uint colorU = showActions ? ImGui.GetColorU32(new Vector4(0.34f, 0.36f, 0.4f, 1f)) : 0xff294466;
		uint colorU2 = ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.09f, 0.88f));
		uint colorU3 = ImGui.GetColorU32(new Vector4(0.5f, 0.41f, 0.32f, 1f));
		uint colorU4 = ImGui.GetColorU32(new Vector4(0.35f, 0.35f, 0.38f, 1f));
		uint colorU5 = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f));
		uint colorU6 = ImGui.GetColorU32(new Vector4(0.78f, 0.78f, 0.78f, 0.7f));
		uint colorU7 = ImGui.GetColorU32(new Vector4(1f, 0.95f, 0.2f, 1f));
		uint colorU8 = ImGui.GetColorU32(new Vector4(0.8f, 0.5f, 0.2f, 1f));
		uint colorU9 = ImGui.GetColorU32(new Vector4(0.75f, 0.75f, 0.8f, 1f));
		uint colorU10 = ImGui.GetColorU32(new Vector4(1f, 0.84f, 0f, 1f));
		uint colorU11 = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.13f));
		uint colorU12 = ImGui.GetColorU32(new Vector4(0.64f, 0.66f, 0.7f, 1f));
		uint colorU13 = ImGui.GetColorU32(new Vector4(131f / 255f, 192f / 255f, 154f / 255f, 1f));
		uint colorU14 = ImGui.GetColorU32(new Vector4(145f / 255f, 178f / 255f, 197f / 255f, 1f));
		bool flag = _ddHost?.AssistModeActive ?? false;
		HashSet<int> hashSet = null;
		IReadOnlyList<int> readOnlyList = null;
		if (flag)
		{
			try
			{
				FloorWorkDebugSnapshot floorWorkDebugSnapshot = _ddHost?.FloorController.GetDebugSnapshot();
				if (floorWorkDebugSnapshot != null)
				{
					hashSet = floorWorkDebugSnapshot.CompletedRooms;
					readOnlyList = floorWorkDebugSnapshot.RoomPath;
				}
			}
			catch
			{
			}
		}
		Span<InstanceContentDeepDungeon.RoomFlags> mapData = deepDungeon->MapData;
		bool[] array2 = new bool[25];
		for (int k = 0; k < array2.Length; k++)
		{
			array2[k] = MapPos.TryGetRoomCenter(deepDungeon, k, out var _);
		}
		bool flag2 = DeepDungeonBoardFormResolver.TryResolve(array2, out var form);
		for (int l = 0; l < mapData.Length; l++)
		{
			int num2 = l / 5;
			int num3 = l % 5;
			Vector2 center2 = cursorScreenPos + new Vector2((float)num3 * 42f * unit, (float)num2 * 42f * unit) + new Vector2(18f, 18f) * unit;
			DrawConnectionRoad(windowDrawList, center2, 36f * unit, 6f * unit, ((mapData[l] & InstanceContentDeepDungeon.RoomFlags.Revealed) != 0) ? colorU5 : colorU6, mapData[l]);
		}
		for (int m = 0; m < mapData.Length; m++)
		{
			int num4 = m / 5;
			int num5 = m % 5;
			Vector2 vector = cursorScreenPos + new Vector2((float)num5 * 42f * unit, (float)num4 * 42f * unit);
			Vector2 vector2 = vector + new Vector2(36f, 36f) * unit;
			Vector2 center3 = (vector + vector2) * 0.5f;
			InstanceContentDeepDungeon.RoomFlags num6 = mapData[m];
			bool flag3 = num6 != InstanceContentDeepDungeon.RoomFlags.None;
			bool flag4 = (num6 & InstanceContentDeepDungeon.RoomFlags.Revealed) != 0;
			bool flag5 = (num6 & InstanceContentDeepDungeon.RoomFlags.Home) != 0;
			bool flag6 = (num6 & InstanceContentDeepDungeon.RoomFlags.Passage) != 0;
			bool flag7 = (num6 & InstanceContentDeepDungeon.RoomFlags.Return) != 0;
			bool flag8 = MapPos.TryGetRoomCenter(deepDungeon, m, out var center4);
			uint col;
			if (flag2 && DeepDungeonBoardFormResolver.IsBrownStructuralCell(form, m))
			{
				col = colorU3;
			}
			else
			{
				col = (flag4 ? colorU : colorU2);
			}
			windowDrawList.AddRectFilled(vector, vector2, col, 4f);
			if ((flag3 & flag8) && !flag4)
			{
				DrawHatch(windowDrawList, vector, vector2, colorU11, 6f, 1.2f);
			}
			uint col2 = !showActions && flag4 ? 0xff409fea : colorU12;
			float thickness = 1.5f;
			if (flag)
			{
				bool flag9 = hashSet?.Contains(m) ?? false;
				if (flag9 || (readOnlyList != null && readOnlyList.Contains(m)))
				{
					col2 = (flag9 ? colorU13 : colorU14);
					thickness = 2.25f;
				}
			}
			windowDrawList.AddRect(vector, vector2, col2, 4f, ImDrawFlags.RoundCornersAll, thickness);
			if (flag5)
			{
				DrawDeepDungeonLandmark(windowDrawList, vector, unit, DeepDungeonLandmarkKind.Home, active: false);
			}
			if (flag6)
			{
				DrawDeepDungeonLandmark(windowDrawList, vector, unit, DeepDungeonLandmarkKind.Passage, deepDungeon->PassageProgress >= 11);
			}
			else if (flag7)
			{
				DrawDeepDungeonLandmark(windowDrawList, vector, unit, DeepDungeonLandmarkKind.Return, deepDungeon->ReturnProgress >= 11);
			}
			int markerCount = markerCounts[m];
			if (markerCount > 0)
			{
				float num7 = 8f * unit;
				for (int n = 0; n < markerCount; n++)
				{
					Vector2 vector3 = vector + new Vector2(2f + (float)n * (num7 + 2f), 2f);
					Vector2 pMax = vector3 + new Vector2(num7, num7);
					windowDrawList.AddRectFilled(vector3, pMax, markers[m * MarkersPerRoom + n] switch
					{
						1 => colorU8,
						2 => colorU9,
						3 => colorU10,
						_ => colorU8,
					}, 2f);
					windowDrawList.AddRect(vector3, pMax, colorU4, 2f);
				}
			}
			if (m == localPlayerRoomIndex)
			{
				float num8 = 0f;
				try
				{
					num8 = Service.LocalPlayer?.Rotation ?? 0f;
				}
				catch
				{
				}
				DrawPlayerArrow(windowDrawList, center3, (float)Math.PI - num8, colorU7);
			}
			ImGui.SetCursorScreenPos(vector);
			ImU8String strId = new ImU8String(12, 1);
			strId.AppendLiteral("dd_room_btn_");
			strId.AppendFormatted(m);
			ImGui.InvisibleButton(strId, new Vector2(36f, 36f) * unit);
			bool flag10 = flag8 | flag6;
			if (ImGui.IsItemHovered())
			{
				uint colorU15 = ImGui.GetColorU32(flag10 ? new Vector4(0.2f, 0.6f, 0.3f, 0.25f) : new Vector4(0.5f, 0.5f, 0.5f, 0.2f));
				windowDrawList.AddRectFilled(vector, vector2, colorU15, 4f);
				if (!flag10)
				{
					ImGui.SetTooltip(L10n.Text("当前楼层组或地图布局没有可用的房间中心。", "No room centers available for these floors or layout."));
				}
				else if (flag6 && !flag8)
				{
					ImGui.SetTooltip(L10n.Text("点击以直接前往通路。", "Click to go to the Cairn of Passage."));
				}
				num = m;
			}
			if (flag3 && ImGui.IsItemClicked(ImGuiMouseButton.Right))
			{
				ToggleRoomPresentation(deepDungeon, m);
			}
			if (!flag10 || !ImGui.IsItemClicked(ImGuiMouseButton.Left))
			{
				continue;
			}
			try
			{
				if (localPlayerRoomIndex >= 0 && !IsRoomReachable(deepDungeon, localPlayerRoomIndex, m))
				{
					Service.Log.Info($"[Necromancer] 目标房间 {m} 目前不可通行，已拒绝导航。");
				}
				else if (flag6)
				{
					if (PassageLocator.TryResolveRequestedRoom(deepDungeon, m, out var destination, out var usedActor))
					{
						if (VNav.SimpleMove.PathfindAndMoveTo(destination))
						{
							if (usedActor)
							{
								ClearPendingPassageFollowup();
							}
							else
							{
								BeginPassageFollowup(deepDungeon, m);
							}
						}
						else
						{
							Service.Log.Warning("[Necromancer] 无法启动导航前往通路，请稍后重试。");
						}
					}
					else
					{
						Service.Log.Warning("[Necromancer] 无法解析通路位置，请稍后再试。");
					}
				}
				else if (flag8)
				{
					ClearPendingPassageFollowup();
					TryNavigateWithRoomFallback(deepDungeon, localPlayerRoomIndex, m, center4);
				}
			}
			catch (Exception value)
			{
				Service.Log.Error($"[Necromancer] Click-to-move failed for room {m}: {value}");
			}
		}
		if (showActions)
		{
			for (int num9 = 0; num9 < 5; num9++)
			{
				for (int num10 = 0; num10 < 5; num10++)
				{
					int num11 = num9 * 5 + num10;
					Vector2 vector4 = cursorScreenPos + new Vector2((float)num10 * 42f * unit, (float)num9 * 42f * unit);
					Vector2 vector5 = vector4 + new Vector2(36f, 36f) * unit;
					Vector2 vector6 = (vector4 + vector5) * 0.5f;
					string text = num11.ToString();
					Vector2 vector7 = ImGui.CalcTextSize(text);
					Vector2 pos = vector6 - vector7 * 0.5f;
					uint colorU16 = ImGui.GetColorU32(Vector4.One);
					windowDrawList.AddText(pos, colorU16, text);
				}
			}
		}
		ImGui.SetCursorPos(cursorPos);
		ImGui.Dummy(size);
		ImGui.EndGroup();
		if (!stackItems) ImGui.SameLine(0f, 16f * ImGuiHelpers.GlobalScale);
		ImGui.BeginGroup();
		if (showActions)
		{
			DrawRealWorldCenterMapPanel(deepDungeon);
		}
		else
		{
			DrawPomanderMagicitePanel(deepDungeon, unit);
		}
		ImGui.EndGroup();
		ImGui.NewLine();
		if (showActions)
		{
			var (flag11, flag12) = GetPalantirStatus();
			if (flag11)
			{
				if (flag12)
				{
					ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1f, 0.85f, 0.3f, 1f), L10n.Text("警告：无法从 Palantir 获取数据，使用先前读取的标记。", "Palantir unavailable. Using cached markers."));
				}
				else
				{
					ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.35f, 0.35f, 1f), L10n.Text("警告：无法从 Palantir 获取数据，且本机无标记资料。", "Palantir unavailable. No local markers."));
				}
			}
			ImGui.Spacing();
			try
			{
				_ = Service.LocalPlayer?.Position;
				if (_configuration.NecromancerShowRoomCenterOverlay)
				{
					for (int num12 = 0; num12 < 25; num12++)
					{
						if (MapPos.TryGetRoomCenter(deepDungeon, num12, out var center5))
						{
							uint colorU17 = ImGui.GetColorU32(new Vector4(0.15f, 0.95f, 0.25f, 1f));
							WorldDrawHelper.DrawWorldCircle(center5, 2f, colorU17);
							WorldDrawHelper.DrawWorldLine(center5 + new Vector3(-1.5f, 0f, 0f), center5 + new Vector3(1.5f, 0f, 0f), colorU17);
							WorldDrawHelper.DrawWorldLine(center5 + new Vector3(0f, 0f, -1.5f), center5 + new Vector3(0f, 0f, 1.5f), colorU17);
							if (num12 == num)
							{
								uint colorU18 = ImGui.GetColorU32(new Vector4(1f, 0.95f, 0.15f, 1f));
								WorldDrawHelper.DrawWorldCircle(center5, 2.6f, colorU18);
							}
						}
					}
				}
				if (_configuration.NecromancerShowTrapOverlay)
				{
					try
					{
						List<Vector3> trapPositionsCurrentTerritory = PalantirData.GetTrapPositionsCurrentTerritory();
						if (trapPositionsCurrentTerritory != null && trapPositionsCurrentTerritory.Count > 0)
						{
							uint colorU19 = ImGui.GetColorU32(new Vector4(1f, 0.25f, 0.25f, 1f));
							foreach (Vector3 item in trapPositionsCurrentTerritory)
							{
								Vector3 vector8 = new Vector3(item.X, item.Y, item.Z);
								WorldDrawHelper.DrawWorldCircle(vector8, 1.6f, colorU19);
								WorldDrawHelper.DrawWorldLine(vector8 + new Vector3(-1f, 0f, -1f), vector8 + new Vector3(1f, 0f, 1f), colorU19);
								WorldDrawHelper.DrawWorldLine(vector8 + new Vector3(-1f, 0f, 1f), vector8 + new Vector3(1f, 0f, -1f), colorU19);
							}
						}
					}
					catch
					{
					}
				}
				try
				{
					FloorWorkDebugSnapshot floorWorkDebugSnapshot2 = _ddHost?.FloorController.GetDebugSnapshot();
					if (floorWorkDebugSnapshot2 != null && _configuration.NecromancerShowRoomPathOverlay && floorWorkDebugSnapshot2.RoomPath != null && floorWorkDebugSnapshot2.RoomPath.Count > 0)
					{
						uint colorU20 = ImGui.GetColorU32(new Vector4(0.5f, 0.5f, 0.5f, 0.6f));
						uint colorU21 = ImGui.GetColorU32(new Vector4(0.2f, 1f, 0.2f, 1f));
						uint colorU22 = ImGui.GetColorU32(new Vector4(1f, 0.9f, 0.2f, 0.8f));
						uint colorU23 = ImGui.GetColorU32(new Vector4(0.6f, 0.8f, 1f, 0.5f));
						for (int num13 = 0; num13 < floorWorkDebugSnapshot2.RoomPath.Count - 1; num13++)
						{
							int roomIndex2 = floorWorkDebugSnapshot2.RoomPath[num13];
							int roomIndex3 = floorWorkDebugSnapshot2.RoomPath[num13 + 1];
							if (MapPos.TryGetRoomCenter(deepDungeon, roomIndex2, out var center6) && MapPos.TryGetRoomCenter(deepDungeon, roomIndex3, out var center7))
							{
								WorldDrawHelper.DrawWorldLine(center6, center7, colorU23);
							}
						}
						for (int num14 = 0; num14 < floorWorkDebugSnapshot2.RoomPath.Count; num14++)
						{
							int num15 = floorWorkDebugSnapshot2.RoomPath[num14];
							if (MapPos.TryGetRoomCenter(deepDungeon, num15, out var center8))
							{
								bool flag13 = floorWorkDebugSnapshot2.CompletedRooms.Contains(num15);
								bool flag14 = num14 == floorWorkDebugSnapshot2.CurrentRoomIdx;
								uint color;
								if (flag13)
								{
									color = colorU20;
								}
								else
								{
									color = (flag14 ? colorU21 : colorU22);
								}
								float radius = (flag14 ? 2.5f : 1.5f);
								WorldDrawHelper.DrawWorldCircle(center8, radius, color);
							}
						}
					}
				}
				catch
				{
				}
				if (_showBgCollisionOverlay && _configuration.NecromancerShowBgCollisionOverlay)
				{
					try
					{
						_bgCollisionDebug.DrawWorldOverlay();
					}
					catch (Exception value2)
					{
						try
						{
							Service.Log.Error($"[Necromancer] BG collision overlay error: {value2}");
						}
						catch
						{
						}
					}
				}
			}
			catch
			{
			}
		}
		if (_selectedRoomIndex >= 0 && _selectedRoomIndex < mapData.Length)
		{
			int num16 = _selectedRoomIndex / 5;
			int num17 = _selectedRoomIndex % 5;
			Vector2 vector9 = cursorScreenPos + new Vector2((float)num17 * 42f * unit, (float)num16 * 42f * unit);
			DrawDeepDungeonRoomSelectionBrackets(windowDrawList, vector9, vector9 + new Vector2(36f, 36f) * unit, 7f, 2f);
		}
		static void DrawConnectionRoad(ImDrawListPtr dl, Vector2 vector10, float tileSize, float gap, uint col3, InstanceContentDeepDungeon.RoomFlags flags)
		{
			float thick = 3f;
			uint shadow = ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f));
			float shadowThick = thick + 1f;
			float halfTile = tileSize * 0.5f;
			if ((flags & InstanceContentDeepDungeon.RoomFlags.ConnectionN) != 0)
			{
				Draw(new Vector2(0f, -1f));
			}
			if ((flags & InstanceContentDeepDungeon.RoomFlags.ConnectionS) != 0)
			{
				Draw(new Vector2(0f, 1f));
			}
			if ((flags & InstanceContentDeepDungeon.RoomFlags.ConnectionW) != 0)
			{
				Draw(new Vector2(-1f, 0f));
			}
			if ((flags & InstanceContentDeepDungeon.RoomFlags.ConnectionE) != 0)
			{
				Draw(new Vector2(1f, 0f));
			}
			void Draw(Vector2 direction)
			{
				Vector2 p = vector10 + direction * halfTile;
				Vector2 p2 = vector10 + direction * (halfTile + gap);
				dl.AddLine(p, p2, shadow, shadowThick);
				dl.AddLine(p, p2, col3, thick);
			}
		}
		static void DrawHatch(ImDrawListPtr dl, Vector2 topLeft, Vector2 bottomRight, uint col3, float spacing, float thickness2)
		{
			Vector2 vector10 = bottomRight - topLeft;
			for (float num18 = 0f - vector10.Y; num18 <= vector10.X; num18 += spacing)
			{
				Vector2 p = new Vector2(topLeft.X + MathF.Max(num18, 0f), topLeft.Y + MathF.Max(0f - num18, 0f));
				float num19 = p.X + vector10.Y;
				float num20 = p.Y + vector10.Y;
				if (num19 > bottomRight.X)
				{
					float num21 = bottomRight.X - p.X;
					num19 = bottomRight.X;
					num20 = p.Y + num21;
				}
				if (num20 > bottomRight.Y)
				{
					float num22 = bottomRight.Y - p.Y;
					num20 = bottomRight.Y;
					num19 = p.X + num22;
				}
				dl.AddLine(p, new Vector2(num19, num20), col3, thickness2);
			}
		}
	}
}
