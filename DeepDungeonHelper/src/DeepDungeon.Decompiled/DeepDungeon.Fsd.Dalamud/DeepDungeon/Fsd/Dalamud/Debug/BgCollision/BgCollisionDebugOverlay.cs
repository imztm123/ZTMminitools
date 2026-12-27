using System;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math;

namespace DeepDungeon.Fsd.Dalamud.Debug.BgCollision;

internal class BgCollisionDebugOverlay
{
	private enum AxisPair
	{
		XY,
		XZ,
		YZ
	}

	private const ulong DefaultMaterialValue = 25600uL;

	private const ulong DefaultMaterialMask = 137438953471uL;

	private ulong _materialValue = 25600uL;

	private ulong _materialMask = 137438953471uL;

	private string _materialValueText = 25600uL.ToString("X");

	private string _materialMaskText = 137438953471uL.ToString("X");

	private bool _materialValueInvalid;

	private bool _materialMaskInvalid;

	private static readonly uint BoxColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.96f, 0.54f, 0.23f, 1f));

	private static readonly uint CylinderColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.65f, 0.93f, 0.29f, 1f));

	private static readonly uint SphereColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.35f, 0.82f, 1f, 1f));

	private static readonly uint PlaneColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.98f, 0.88f, 0.25f, 0.95f));

	private static readonly uint PlaneTwoSidedColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.93f, 0.46f, 0.82f, 0.95f));

	private static readonly (int, int)[] BoxEdges = new (int, int)[12]
	{
		(0, 1),
		(0, 2),
		(1, 3),
		(2, 3),
		(4, 5),
		(4, 6),
		(5, 7),
		(6, 7),
		(0, 4),
		(1, 5),
		(2, 6),
		(3, 7)
	};

	public void DrawConfigUi()
	{
		ImGui.Spacing();
		ImGui.TextColored(new Vector4(0.65f, 0.85f, 1f, 1f), L10n.Text("背景碰撞叠加层", "Collision overlay"));
		ImGui.TextWrapped(L10n.Text("显示材质符合 (值 & 掩码) == (碰撞体 & 掩码) 的解析式背景碰撞图形（盒体、圆柱体、球体和平面）。", "Show boxes, cylinders, spheres and planes with matching masked material values."));
		DrawHexInput(L10n.Text("材质值（十六进位）", "Material (hex)"), ref _materialValueText, ref _materialValue, ref _materialValueInvalid);
		DrawHexInput(L10n.Text("材质掩码（十六进位）", "Mask (hex)"), ref _materialMaskText, ref _materialMask, ref _materialMaskInvalid);
		ImGui.SameLine();
		if (ImGui.SmallButton(L10n.Text("重置##bgcollision", "Reset##bgcollision")))
		{
			ResetFilter();
		}
	}

	public unsafe void DrawWorldOverlay()
	{
		Framework* ptr = Framework.Instance();
		if (ptr == null)
		{
			return;
		}
		BGCollisionModule* bGCollisionModule = ptr->BGCollisionModule;
		if (bGCollisionModule == null)
		{
			return;
		}
		SceneManager* sceneManager = bGCollisionModule->SceneManager;
		if (sceneManager == null)
		{
			return;
		}
		NodeEnumerator<SceneWrapper> enumerator = sceneManager->Scenes.GetEnumerator();
		AABB aABB = default;
		while (enumerator.MoveNext())
		{
			Scene* scene = enumerator.Current->Scene;
			if (scene == null)
			{
				continue;
			}
			NodeEnumerator<Collider> enumerator2 = scene->Colliders.GetEnumerator();
			while (enumerator2.MoveNext())
			{
				Collider* current = enumerator2.Current;
				if (current == null)
				{
					continue;
				}
				ColliderType colliderType = current->GetColliderType();
				if (IsAnalytic(colliderType) && MatchesMaterial(current))
				{
					current->GetWorldBB(&aABB);
					Vector3 worldPos = (aABB.Min + aABB.Max) * 0.5f;
					WorldDrawHelper.DrawWorldLabel(ImGui.GetBackgroundDrawList(), worldPos, $"{colliderType} 0x{current->ObjectMaterialValue:X} v{current->VisibilityFlags} l{current->LayerMask:X}", uint.MaxValue, 3221225472u);
					switch (colliderType)
					{
					case ColliderType.Box:
						DrawBox((ColliderBox*)current);
						break;
					case ColliderType.Cylinder:
						DrawCylinder((ColliderCylinder*)current);
						break;
					case ColliderType.Sphere:
						DrawSphere((ColliderSphere*)current);
						break;
					case ColliderType.Plane:
						DrawPlane((ColliderPlane*)current, PlaneColor);
						break;
					case ColliderType.PlaneTwoSided:
						DrawPlane((ColliderPlane*)current, PlaneTwoSidedColor);
						break;
					}
				}
			}
		}
	}

	private static bool IsAnalytic(ColliderType type)
	{
		if ((uint)(type - 3) <= 4u)
		{
			return true;
		}
		return false;
	}

	private unsafe bool MatchesMaterial(Collider* collider)
	{
		if (_materialMask == 0L)
		{
			return true;
		}
		return ((collider->ObjectMaterialValue ^ _materialValue) & _materialMask) == 0;
	}

	private unsafe void DrawBox(ColliderBox* collider)
	{
		Matrix4x3 matrix = collider->World;
		Span<Vector3> span = stackalloc Vector3[8];
		int num = 0;
		for (int i = -1; i <= 1; i += 2)
		{
			for (int j = -1; j <= 1; j += 2)
			{
				for (int k = -1; k <= 1; k += 2)
				{
					span[num++] = Transform(ref matrix, i, j, k);
				}
			}
		}
		(int, int)[] boxEdges = BoxEdges;
		for (int l = 0; l < boxEdges.Length; l++)
		{
			var (index, index2) = boxEdges[l];
			WorldDrawHelper.DrawWorldLine(span[index], span[index2], BoxColor);
		}
	}

	private unsafe void DrawCylinder(ColliderCylinder* collider)
	{
		Matrix4x3 matrix = collider->World;
		Vector3 end = default;
		Vector3 end2 = default;
		bool flag = false;
		Vector3 start = default;
		Vector3 start2 = default;
		for (int i = 0; i <= 32; i++)
		{
			float x = (float)(Math.PI * 2.0 * (double)i / 32.0);
			float x2 = MathF.Sin(x);
			float z = MathF.Cos(x);
			Vector3 vector = Transform(ref matrix, x2, 1f, z);
			Vector3 vector2 = Transform(ref matrix, x2, -1f, z);
			if (!flag)
			{
				end = vector;
				end2 = vector2;
				flag = true;
			}
			else
			{
				WorldDrawHelper.DrawWorldLine(start, vector, CylinderColor);
				WorldDrawHelper.DrawWorldLine(start2, vector2, CylinderColor);
			}
			int num = 8;
			if (num > 0 && i % num == 0)
			{
				WorldDrawHelper.DrawWorldLine(vector, vector2, CylinderColor);
			}
			start = vector;
			start2 = vector2;
		}
		if (flag)
		{
			WorldDrawHelper.DrawWorldLine(start, end, CylinderColor);
			WorldDrawHelper.DrawWorldLine(start2, end2, CylinderColor);
		}
	}

	private unsafe void DrawSphere(ColliderSphere* collider)
	{
		Matrix4x3 matrix = collider->World;
		DrawCircle(ref matrix, AxisPair.XY, SphereColor);
		DrawCircle(ref matrix, AxisPair.XZ, SphereColor);
		DrawCircle(ref matrix, AxisPair.YZ, SphereColor);
	}

	private unsafe void DrawPlane(ColliderPlane* collider, uint color)
	{
		Matrix4x3 matrix = collider->World;
		Vector3 vector = Transform(ref matrix, -1f, -1f, 0f);
		Vector3 vector2 = Transform(ref matrix, -1f, 1f, 0f);
		Vector3 vector3 = Transform(ref matrix, 1f, 1f, 0f);
		Vector3 vector4 = Transform(ref matrix, 1f, -1f, 0f);
		WorldDrawHelper.DrawWorldLine(vector, vector2, color);
		WorldDrawHelper.DrawWorldLine(vector2, vector3, color);
		WorldDrawHelper.DrawWorldLine(vector3, vector4, color);
		WorldDrawHelper.DrawWorldLine(vector4, vector, color);
		Vector3 start = Transform(ref matrix, 0f, 0f, 0f);
		Vector3 end = Transform(ref matrix, 0f, 0f, 1.5f);
		WorldDrawHelper.DrawWorldLine(start, end, color);
	}

	private static void DrawCircle(ref Matrix4x3 matrix, AxisPair plane, uint color)
	{
		Vector3 end = default;
		Vector3 start = default;
		for (int i = 0; i <= 48; i++)
		{
			float x = (float)(Math.PI * 2.0 * (double)i / 48.0);
			float num = MathF.Sin(x);
			float num2 = MathF.Cos(x);
			Vector3 vector = plane switch
			{
				AxisPair.XY => new Vector3(num2, num, 0f), 
				AxisPair.XZ => new Vector3(num2, 0f, num), 
				AxisPair.YZ => new Vector3(0f, num2, num), 
				_ => Vector3.Zero, 
			};
			Vector3 vector2 = Transform(ref matrix, vector.X, vector.Y, vector.Z);
			if (i == 0)
			{
				end = vector2;
			}
			else
			{
				WorldDrawHelper.DrawWorldLine(start, vector2, color);
			}
			start = vector2;
		}
		WorldDrawHelper.DrawWorldLine(start, end, color);
	}

	private static Vector3 Transform(ref Matrix4x3 matrix, float x, float y, float z)
	{
		return matrix.TransformCoordinate(new Vector3(x, y, z));
	}

	private static void DrawHexInput(string label, ref string text, ref ulong value, ref bool invalidFlag)
	{
		ImGuiInputTextFlags flags = ImGuiInputTextFlags.CharsHexadecimal | ImGuiInputTextFlags.CharsUppercase | ImGuiInputTextFlags.AutoSelectAll;
		if (ImGui.InputText(label, ref text, 24, flags))
		{
			ulong result;
			if (string.IsNullOrWhiteSpace(text))
			{
				value = 0uL;
				invalidFlag = false;
			}
			else if (ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result))
			{
				value = result;
				invalidFlag = false;
			}
			else
			{
				invalidFlag = true;
			}
		}
		if (invalidFlag)
		{
			ImGui.SameLine();
			ImGui.TextColored(new Vector4(1f, 0.5f, 0.4f, 1f), L10n.Text("无效的十六进位值", "Invalid hexadecimal value"));
		}
	}

	private void ResetFilter()
	{
		_materialValue = 25600uL;
		_materialMask = 137438953471uL;
		_materialValueText = 25600uL.ToString("X");
		_materialMaskText = 137438953471uL.ToString("X");
		_materialValueInvalid = false;
		_materialMaskInvalid = false;
	}
}
