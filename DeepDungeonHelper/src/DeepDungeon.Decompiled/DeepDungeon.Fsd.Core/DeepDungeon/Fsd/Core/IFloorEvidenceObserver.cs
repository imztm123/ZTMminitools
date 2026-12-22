namespace DeepDungeon.Fsd.Core;

public interface IFloorEvidenceObserver
{
	void OnFloorEvidencePersisted(FloorEvidenceBundle bundle);
}
