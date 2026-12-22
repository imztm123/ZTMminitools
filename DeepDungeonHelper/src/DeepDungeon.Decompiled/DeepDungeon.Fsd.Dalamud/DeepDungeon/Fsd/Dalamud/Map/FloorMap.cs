using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Map;

internal sealed class FloorMap
{
	internal readonly record struct Door(int Cell, int Connection, Matrix4x4 Box);

	internal static readonly NavigationClearance Clearance = new NavigationClearance(0.5f, 0.1f);

	private static FloorMapKey? cachedKey;

	private static FloorMap? cached;

	private static FloorMapKey? failedKey;

	private static long nextReadAt;

	private static (FloorMapKey Key, byte Floor, string Error)? terminalReadError;

	private static string? failedReadError;

	internal readonly Vector3?[] Centers = new Vector3?[25];

	internal readonly Door[] Doors;

	internal readonly int Width;

	internal readonly int Height;

	internal readonly Vector3 Origin;

	internal readonly float PixelSize;

	internal readonly byte[] Bits;

	internal readonly int RowBytes;

	internal static bool Failed { get; private set; }

	internal static string Error { get; private set; } = "";

	internal FloorMapKey Key { get; }

	internal string Source { get; }

	internal float SourcePixelSize { get; }

	internal static FloorMap? Get(FloorMapKey key, byte floor = 0)
	{
		Failed = false;
		FloorMapKey value = key;
		FloorMapKey? floorMapKey = cachedKey;
		if (value == floorMapKey)
		{
			Error = "";
			return cached;
		}
		(FloorMapKey, byte, string)? tuple = terminalReadError;
		if (tuple.HasValue)
		{
			(FloorMapKey, byte, string) valueOrDefault = tuple.GetValueOrDefault();
			if (key == valueOrDefault.Item1 && (floor == 0 || floor == valueOrDefault.Item2))
			{
				Error = valueOrDefault.Item3;
				Failed = true;
				return null;
			}
		}
		ILiveFloorMaps activeLive = FloorMapSource.ActiveLive;
		if (activeLive != null && !activeLive.Ensure(key, floor))
		{
			Error = activeLive.Status;
			Failed = activeLive.Failed;
			return null;
		}
		long tickCount = Environment.TickCount64;
		value = key;
		floorMapKey = failedKey;
		if (floorMapKey.HasValue && value == floorMapKey.GetValueOrDefault() && tickCount < nextReadAt)
		{
			Error = failedReadError ?? "";
			return null;
		}
		Error = "";
		try
		{
			using Stream stream = ((activeLive == null) ? FloorMapSource.OpenBuiltIn(key) : File.OpenRead(activeLive.MapPath(key)));
			using GZipStream input = new GZipStream(stream, CompressionMode.Decompress);
			using BinaryReader reader = new BinaryReader(input);
			cached = new FloorMap(key, reader, (activeLive == null) ? "built-in" : "client-layout:vnav");
			cachedKey = key;
			failedKey = null;
			return cached;
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is EndOfStreamException)
		{
			ReportError(key, ex.Message);
			if (activeLive == null || !activeLive.RejectMap(key))
			{
				terminalReadError = (key, floor, Error);
				Failed = true;
			}
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
		{
			ReportError(key, ex2.Message);
			if (!(ex2 is FileNotFoundException))
			{
				if (!(ex2 is IOException))
				{
					goto IL_0268;
				}
				int num = ex2.HResult & 0xFFFF;
				if (num != 32 && num != 33)
				{
					goto IL_0268;
				}
			}
			goto end_IL_021c;
			IL_0268:
			terminalReadError = (key, floor, Error);
			Failed = true;
			end_IL_021c:;
		}
		failedKey = key;
		failedReadError = Error;
		nextReadAt = tickCount + 1000;
		return null;
	}

	internal static void Reset()
	{
		cachedKey = null;
		failedKey = null;
		terminalReadError = null;
		cached = null;
		Error = "";
	}

	private static void ReportError(FloorMapKey key, string detail)
	{
		string text = $"地宫 {key.Dungeon}、第 {key.Set} 组、区域 {key.Territory}、版型 {key.Layout}：{detail}";
		FloorMapKey floorMapKey = key;
		FloorMapKey? floorMapKey2 = failedKey;
		if (!floorMapKey2.HasValue || floorMapKey != floorMapKey2.GetValueOrDefault() || text != failedReadError)
		{
			Service.Log.Error(text);
		}
		Error = text;
	}

	private FloorMap(FloorMapKey key, BinaryReader reader, string source)
	{
		Key = key;
		Width = reader.ReadInt32();
		Height = reader.ReadInt32();
		Origin = new Vector3(reader.ReadSingle(), 0f, reader.ReadSingle());
		PixelSize = reader.ReadSingle();
		int num = reader.ReadInt32();
		if (Width <= 0 || Height <= 0 || !float.IsFinite(Origin.X) || !float.IsFinite(Origin.Z) || !float.IsFinite(PixelSize) || PixelSize <= 0f || num < 0 || num > Centers.Length)
		{
			throw new InvalidDataException("底图的尺寸或房间资料无效。");
		}
		for (int i = 0; i < num; i++)
		{
			int num2 = reader.ReadInt32();
			if ((uint)num2 >= Centers.Length || Centers[num2].HasValue)
			{
				throw new InvalidDataException("底图的房间索引无效。");
			}
			Vector3 value = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
			if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
			{
				throw new InvalidDataException("底图的房间座标无效。");
			}
			Centers[num2] = value;
		}
		int num3 = reader.ReadInt32();
		if (num3 < 0)
		{
			throw new InvalidDataException("底图的门数量无效。");
		}
		List<Door> list = new List<Door>(Math.Min(num3, Centers.Length * 4));
		for (int j = 0; j < num3; j++)
		{
			int num4 = reader.ReadInt32();
			int num5 = reader.ReadInt32();
			bool flag = (uint)num4 >= Centers.Length;
			if (!flag)
			{
				bool flag2 = (((uint)(num5 - 1) <= 1u || num5 == 4 || num5 == 8) ? true : false);
				flag = !flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("底图的门索引或方向无效。");
			}
			Matrix4x4 identity = Matrix4x4.Identity;
			identity.M11 = reader.ReadSingle();
			identity.M13 = reader.ReadSingle();
			identity.M21 = reader.ReadSingle();
			identity.M23 = reader.ReadSingle();
			identity.M31 = reader.ReadSingle();
			identity.M33 = reader.ReadSingle();
			identity.M41 = reader.ReadSingle();
			identity.M43 = reader.ReadSingle();
			list.Add(new Door(num4, num5, identity));
		}
		Doors = list.ToArray();
		RowBytes = (int)(((long)Width + 31L) / 32 * 4);
		long num6 = (long)RowBytes * (long)Height;
		if (num6 > Array.MaxLength)
		{
			throw new InvalidDataException("底图点阵尺寸超出可读范围。");
		}
		byte[] array = new byte[(int)num6];
		reader.BaseStream.ReadExactly(array);
		if (reader.BaseStream.ReadByte() != -1)
		{
			throw new InvalidDataException("底图含有未预期的资料。");
		}
		Bits = array;
		Source = source;
		SourcePixelSize = PixelSize;
		float bakedBodyRadius = 0.5f;
		int num7 = Clearance.WholeCellBorder(PixelSize, bakedBodyRadius);
		for (int k = 0; k < num7; k++)
		{
			Bits = WholeCellObstacles(Bits, RowBytes, Height);
		}
	}

	private static byte[] WholeCellObstacles(byte[] centers, int stride, int height)
	{
		byte[] array = new byte[centers.Length];
		Array.Fill(array, byte.MaxValue);
		for (int i = 1; i < height - 1; i++)
		{
			for (int j = 0; j < stride; j++)
			{
				int num = i * stride + j;
				int num2 = centers[num - stride] | centers[num] | centers[num + stride];
				int num3 = ((j == 0) ? 255 : (centers[num - stride - 1] | centers[num - 1] | centers[num + stride - 1]));
				int num4 = ((j + 1 == stride) ? 255 : (centers[num - stride + 1] | centers[num + 1] | centers[num + stride + 1]));
				array[num] = (byte)(num2 | (num2 << 1) | (num2 >> 1) | ((num3 & 1) << 7) | ((num4 & 0x80) >> 7));
			}
		}
		return array;
	}
}
