using System.Collections.Generic;

namespace DeepDungeon.Fsd.Dalamud.Items;

public static class DeepDungeonItems
{
	public const uint PotdPotsherd = 15422u;

	public const uint HohPotsherd = 23164u;

	public const uint EoPotsherd = 38941u;

	public const uint PtPotsherd = 46186u;

	public static readonly uint[] PotdHoards = new uint[4] { 16170u, 16171u, 16172u, 16173u };

	public static readonly uint[] HohHoards = new uint[3] { 23223u, 23224u, 23225u };

	public static readonly uint[] EoHoards = new uint[3] { 38945u, 38946u, 38947u };

	public static readonly uint[] PtHoards = new uint[3] { 47104u, 47105u, 47106u };

	public static void PreRegisterAll()
	{
		ItemManager.Initialize();
		foreach (uint item in allIds())
		{
			try
			{
				ItemManager.GetOrRegister(item);
			}
			catch
			{
			}
		}
		static IEnumerable<uint> allIds()
		{
			yield return 15422u;
			yield return 23164u;
			yield return 38941u;
			yield return 46186u;
			uint[] potdHoards = PotdHoards;
			for (int i = 0; i < potdHoards.Length; i++)
			{
				yield return potdHoards[i];
			}
			potdHoards = HohHoards;
			for (int i = 0; i < potdHoards.Length; i++)
			{
				yield return potdHoards[i];
			}
			potdHoards = EoHoards;
			for (int i = 0; i < potdHoards.Length; i++)
			{
				yield return potdHoards[i];
			}
			potdHoards = PtHoards;
			for (int i = 0; i < potdHoards.Length; i++)
			{
				yield return potdHoards[i];
			}
		}
	}
}
