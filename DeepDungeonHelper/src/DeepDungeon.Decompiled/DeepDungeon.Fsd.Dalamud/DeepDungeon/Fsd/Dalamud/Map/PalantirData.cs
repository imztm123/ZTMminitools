using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Map;

public static class PalantirData
{
	private sealed class Marker
	{
		public string Type { get; } = "Trap";

		public float X { get; }

		public float Y { get; }

		public float Z { get; }

		public Marker(string type, float x, float y, float z)
		{
			Type = type;
			X = x;
			Y = y;
			Z = z;
		}
	}

	private const string ImportReportFilePrefix = "DeepDungeonPalantirImport";

	private static readonly object _lock = new object();

	private static readonly Dictionary<ushort, List<Marker>> _markersByTerritory = new Dictionary<ushort, List<Marker>>();

	private static readonly Dictionary<ushort, int> _validCountByTerritory = new Dictionary<ushort, int>();

	private static int _revision;

	internal static (int Revision, int Count) Snapshot(ushort territory)
	{
		lock (_lock)
		{
			return (_revision, _lastTerritory == territory ? _validCountByTerritory.GetValueOrDefault(territory) : 0);
		}
	}

	private static ushort _lastTerritory;

	private static bool _lastFetchSucceeded;

	public static bool LastFetchFailedForCurrentTerritory
	{
		get
		{
			lock (_lock)
			{
				return !_lastFetchSucceeded && _lastTerritory != 0;
			}
		}
	}

	public static bool HasMarkersForCurrentTerritory
	{
		get
		{
			lock (_lock)
			{
				int value;
				return _validCountByTerritory.TryGetValue(_lastTerritory, out value) && value > 0;
			}
		}
	}

	public static void OnEnterDeepDungeon()
	{
		lock (_lock)
		{
			ushort num = (_lastTerritory = (ushort)Service.ClientState.TerritoryType);
			_revision++;
			_lastFetchSucceeded = false;
			if (TryFetchFromPalantir_NoLock(num, out List<Marker> markers, out PalantirTerritoryImportReport importReport))
			{
				_markersByTerritory[num] = markers;
				_validCountByTerritory[num] = importReport.ValidMarkerCount;
				_lastFetchSucceeded = importReport.ValidMarkerCount > 0;
				// A diagnostic report write failure must not discard usable markers.
				SaveImportReport_NoLock(importReport);
				if (importReport.QuarantinedMarkerCount > 0)
				{
					Service.Log.Warning($"[PalantirData] Territory {num}: imported {importReport.SourceMarkerCount} source markers; {importReport.ValidMarkerCount} valid and {importReport.QuarantinedMarkerCount} explicitly quarantined. See {"DeepDungeonPalantirImport"}-{num}.json.");
				}
			}
		}
	}

	private static string GetPalantirDbPath()
	{
		return Path.GetFullPath(Path.Combine(Service.PluginInterface.GetPluginConfigDirectory(), "..", "Palantir", "palantir.db"));
	}

	private static bool TryFetchFromPalantir_NoLock(ushort territoryId, out List<Marker> markers, out PalantirTerritoryImportReport importReport)
	{
		markers = new List<Marker>();
		importReport = new PalantirTerritoryImportReport();
		string palantirDbPath = GetPalantirDbPath();
		if (!File.Exists(palantirDbPath))
		{
            TwTrace.Emit("tw-dependency",new { palantir="missing-file",territoryId },"palantir","missing-file",true);
			try { Service.Log?.Debug("[PalantirData] Palantir markers database not found; Palantir import degrades silently: " + palantirDbPath); } catch { }
			return false;
		}
		Assembly assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault((Assembly a) => a.GetName().Name == "Microsoft.Data.Sqlite");
		if (assembly == null)
		{
			try
			{
				assembly = Assembly.Load("Microsoft.Data.Sqlite");
			}
			catch
			{
			}
		}
		if (assembly == null)
		{
			TwTrace.Emit("tw-dependency",new { palantir="no-sqlite",territoryId },"palantir","no-sqlite",true);
            try { Service.Log?.Debug("[PalantirData] Microsoft.Data.Sqlite is not available; Palantir import degrades silently."); } catch { }
			return false;
		}
		Type type = assembly.GetType("Microsoft.Data.Sqlite.SqliteConnection") ?? throw new InvalidDataException("Loaded Microsoft.Data.Sqlite has no SqliteConnection type.");
		// Bound waits so a Palantir/EF write lock cannot stall the framework thread for ~30 s.
		string text = "Data Source=" + palantirDbPath + ";Mode=ReadOnly;Cache=Private;Default Timeout=2";
		using IDisposable disposable = (IDisposable)(Activator.CreateInstance(type, text) ?? throw new InvalidDataException("Could not create Palantir SQLite connection."));
		type.GetMethod("Open").Invoke(disposable, null);
		ValidateSqliteSchema(type, disposable);
		List<PalantirSourceMarkerRecord> list = new List<PalantirSourceMarkerRecord>();
		using IDisposable cmd = CreateCommand(type, disposable, "SELECT Id, Type, X, Y, Z, Confirmations, Local, Synced " + $"FROM Markers WHERE Territory = {territoryId} ORDER BY Id");
		object obj2 = ExecuteReader(cmd);
		using ((IDisposable)obj2)
		{
			Type type2 = obj2.GetType();
			MethodInfo method = type2.GetMethod("Read");
			MethodInfo method2 = type2.GetMethod("GetInt32", new Type[1] { typeof(int) });
			MethodInfo method3 = type2.GetMethod("GetDouble", new Type[1] { typeof(int) });
			MethodInfo method4 = type2.GetMethod("GetString", new Type[1] { typeof(int) });
			while ((bool)method.Invoke(obj2, null))
			{
				string text2 = (string)method4.Invoke(obj2, new object[1] { 0 });
				int num = (int)method2.Invoke(obj2, new object[1] { 1 });
				float x = ReadExactSingle(method3, obj2, 2, text2, "X");
				float y = ReadExactSingle(method3, obj2, 3, text2, "Y");
				float z = ReadExactSingle(method3, obj2, 4, text2, "Z");
				int confirmations = (int)method2.Invoke(obj2, new object[1] { 5 });
				int num2 = (int)method2.Invoke(obj2, new object[1] { 6 });
				int num3 = (int)method2.Invoke(obj2, new object[1] { 7 });
				if ((num2 != 0 && num2 != 1) || (num3 != 0 && num3 != 1))
				{
					throw new InvalidDataException($"Palantir Markers Id {text2} has unsupported Local/Synced values {num2}/{num3}.");
				}
				string text3 = ((num == 1 || num == 2) ? PalantirImportPolicy.GetQuarantineReason(territoryId, x, y, z) : "unsupportedMarkerType");
				if (text3 == null)
				{
					markers.Add(new Marker((num == 1) ? "Trap" : "Hoard", x, y, z));
				}
				list.Add(new PalantirSourceMarkerRecord
				{
					Id = text2,
					Type = num,
					X = x,
					Y = y,
					Z = z,
					Confirmations = confirmations,
					Local = (num2 == 1),
					Synced = (num3 == 1),
					QuarantineReason = text3
				});
			}
			importReport = PalantirTerritoryImportReport.Create(Path.GetFileName(palantirDbPath), territoryId, list, DateTime.UtcNow);
			TwTrace.Emit("tw-dependency",new { palantir=markers.Count>0?"loaded":list.Count==0?"empty-territory":"no-valid-markers",
                territoryId,valid=markers.Count,source=list.Count },"palantir",$"{territoryId}/{markers.Count}/{list.Count}",true);
            return markers.Count > 0;
		}
	}

	private static void ValidateSqliteSchema(Type connType, IDisposable conn)
	{
		List<PalantirSqliteColumn> list = new List<PalantirSqliteColumn>();
		using IDisposable cmd = CreateCommand(connType, conn, "PRAGMA table_info(Markers)");
		object obj = ExecuteReader(cmd);
		using ((IDisposable)obj)
		{
			Type type = obj.GetType();
			MethodInfo method = type.GetMethod("Read");
			MethodInfo method2 = type.GetMethod("GetInt32", new Type[1] { typeof(int) });
			MethodInfo method3 = type.GetMethod("GetString", new Type[1] { typeof(int) });
			while ((bool)method.Invoke(obj, null))
			{
				list.Add(new PalantirSqliteColumn((int)method2.Invoke(obj, new object[1] { 0 }), (string)method3.Invoke(obj, new object[1] { 1 }), (string)method3.Invoke(obj, new object[1] { 2 }), (int)method2.Invoke(obj, new object[1] { 3 }) != 0, (int)method2.Invoke(obj, new object[1] { 5 }) != 0));
			}
			PalantirImportPolicy.ValidateSqliteSchema(list);
		}
	}

	private static IDisposable CreateCommand(Type connType, IDisposable conn, string commandText)
	{
		object obj = connType.GetMethod("CreateCommand").Invoke(conn, null) ?? throw new InvalidDataException("Could not create Palantir SQLite command.");
		obj.GetType().GetProperty("CommandText").SetValue(obj, commandText);
		return (IDisposable)obj;
	}

	private static object ExecuteReader(IDisposable cmd)
	{
		return (cmd.GetType().GetMethod("ExecuteReader", Type.EmptyTypes) ?? throw new InvalidDataException("Palantir SQLite command has no ExecuteReader method.")).Invoke(cmd, null) ?? throw new InvalidDataException("Palantir SQLite command returned no reader.");
	}

	private static float ReadExactSingle(MethodInfo getDouble, object reader, int ordinal, string id, string coordinate)
	{
		double num = (double)getDouble.Invoke(reader, new object[1] { ordinal });
		float num2 = (float)num;
		if ((double)num2 != num)
		{
			throw new InvalidDataException($"Palantir Markers Id {id} coordinate {coordinate} cannot be represented " + "exactly by Palantir's declared single-precision coordinate contract.");
		}
		return num2;
	}

	public static List<Vector3> GetTrapPositionsCurrentTerritory()
	{
		return GetPositionsCurrentTerritory(includeTraps: true, includeHoards: false);
	}

	public static List<Vector3> GetCandidatePositionsCurrentTerritory()
	{
		return GetPositionsCurrentTerritory(includeTraps: true, includeHoards: true);
	}

	private static List<Vector3> GetPositionsCurrentTerritory(bool includeTraps, bool includeHoards)
	{
		lock (_lock)
		{
			List<Vector3> list = new List<Vector3>();
			if (_markersByTerritory.TryGetValue(_lastTerritory, out List<Marker> value))
			{
				for (int i = 0; i < value.Count; i++)
				{
					Marker marker = value[i];
					if ((((marker.Type == "Trap") & includeTraps) || ((marker.Type == "Hoard") & includeHoards)) && PalantirImportPolicy.GetQuarantineReason(_lastTerritory, marker.X, marker.Y, marker.Z) == null)
					{
						list.Add(new Vector3(marker.X, marker.Y, marker.Z));
					}
				}
			}
			return list;
		}
	}

	private static void SaveImportReport_NoLock(PalantirTerritoryImportReport report)
	{
		string path = Path.Combine(Service.PluginInterface.GetPluginConfigDirectory(), $"{"DeepDungeonPalantirImport"}-{report.TerritoryId}.json");
		string contents = JsonSerializer.Serialize(report, new JsonSerializerOptions
		{
			WriteIndented = true,
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		});
		File.WriteAllText(path, contents);
	}
}
