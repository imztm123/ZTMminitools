using System.Collections.Generic;

namespace DeepDungeon.Fsd.Dalamud.Map;

internal interface ILiveFloorMaps
{
	string Status { get; }

	string ExportStatus { get; }

	bool Failed { get; }

	bool Exporting { get; }

	void Initialize(string configDirectory);

	void Dispose();

	void Observe();

	bool Ensure(FloorMapKey key, byte floor);

	bool RejectMap(FloorMapKey key);

	string MapPath(FloorMapKey key);

	object Configure(Dictionary<string, string> options);

	void Export();

	void UpdateExportStatus();
}
