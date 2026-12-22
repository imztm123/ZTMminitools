using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

public interface INavigator
{
	bool PathfindAndMoveTo(Vector3 dest, bool alignCamera);

	bool RepathTo(Vector3 dest, bool alignCamera);

	void CancelAll();
}
