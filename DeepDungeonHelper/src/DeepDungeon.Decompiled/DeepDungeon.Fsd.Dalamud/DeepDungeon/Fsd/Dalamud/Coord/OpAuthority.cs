namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct OpAuthority(bool Held, float HeldDt, float MaskedDt)
{
	public static readonly OpAuthority None = new OpAuthority(Held: false, 0f, 0f);
}
