#nullable enable
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class UiThemeIntegrationTests
{
	[Fact]
	public void GuideTheme_switches_all_three_themes_and_falls_back_cleanly_for_unknown_or_null_ids()
	{
		try
		{
			GuideTheme.SelectTheme(GuideTheme.DefaultId);
			Assert.Equal("starlight-gold", GuideTheme.CurrentId);
			Assert.False(GuideTheme.Wild);
			Assert.False(GuideTheme.Block);
			Assert.False(GuideTheme.Light);

			GuideTheme.SelectTheme(GuideTheme.PaperId);
			Assert.Equal("wildfire", GuideTheme.CurrentId);
			Assert.True(GuideTheme.Wild);
			Assert.False(GuideTheme.Block);
			Assert.False(GuideTheme.Light);

			GuideTheme.SelectTheme(GuideTheme.BlockId);
			Assert.Equal("block-ruins", GuideTheme.CurrentId);
			Assert.False(GuideTheme.Wild);
			Assert.True(GuideTheme.Block);
			Assert.True(GuideTheme.Light);

			// Unknown / null / empty IDs safely fall back to starlight-gold.
			foreach (string? invalid in new string?[] { null, "", "   ", "unknown-theme", "WILDFIRE" })
			{
				GuideTheme.SelectTheme(invalid);
				Assert.Equal(GuideTheme.DefaultId, GuideTheme.CurrentId);
				Assert.False(GuideTheme.Light);
			}
		}
		finally
		{
			GuideTheme.SelectTheme(GuideTheme.DefaultId);
		}
	}

	private sealed class ThemeRoll(int index) : Random
	{
		public int Calls { get; private set; }

		public override int Next(int maxValue)
		{
			Assert.Equal(3, maxValue);
			Calls++;
			return index;
		}
	}

	[Theory]
	[InlineData(0, GuideTheme.DefaultId)]
	[InlineData(1, GuideTheme.PaperId)]
	[InlineData(2, GuideTheme.BlockId)]
	public void Random_startup_rolls_once_without_overwriting_the_manual_choice(int index, string expected)
	{
		var settings = new FsdSettings { UiThemeId = GuideTheme.PaperId };
		var random = new ThemeRoll(index);
		try
		{
			GuideTheme.StartSession(settings, random);
			Assert.Equal(expected, GuideTheme.CurrentId);
			Assert.Equal(1, random.Calls);
			Assert.Equal(GuideTheme.PaperId, settings.UiThemeId);
			Assert.False(settings.UseFixedUiTheme);
		}
		finally
		{
			GuideTheme.SelectTheme(GuideTheme.DefaultId);
		}
	}

	[Fact]
	public void Fixed_startup_restores_saved_preference_without_rolling_and_handles_unknown_ids()
	{
		var random = new ThemeRoll(0);
		var settings = new FsdSettings { UiThemeId = GuideTheme.BlockId, UseFixedUiTheme = true };
		var loaded = JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(settings))!;
		try
		{
			GuideTheme.StartSession(loaded, random);
			Assert.Equal(GuideTheme.BlockId, GuideTheme.CurrentId);
			loaded.UiThemeId = "unknown";
			GuideTheme.StartSession(loaded, random);
			Assert.Equal(GuideTheme.DefaultId, GuideTheme.CurrentId);
			Assert.Equal(0, random.Calls);
		}
		finally
		{
			GuideTheme.SelectTheme(GuideTheme.DefaultId);
		}
	}

	[Theory]
	[InlineData(GuideTheme.PaperId)]
	[InlineData(GuideTheme.BlockId)]
	public void Title_tooltips_contrast_with_the_current_opaque_popup(string id)
	{
		try
		{
			GuideTheme.SelectTheme(id);
			var text = GuideTheme.Ivory;
			var popup = GuideTheme.LightPopupBackground;
			if(id==GuideTheme.PaperId)
            {
                Assert.True(text.X > .8f && text.Y > .8f && text.Z > .8f);
                Assert.True(popup.X < .2f && popup.Y < .2f && popup.Z < .2f);
            }
            else
            {
                Assert.True(text.X < .2f && text.Y < .2f && text.Z < .2f);
                Assert.True(popup.X > .7f && popup.Y > .7f && popup.Z > .7f);
            }
			Assert.Equal(1f, popup.W);
		}
		finally
		{
			GuideTheme.SelectTheme(GuideTheme.DefaultId);
		}
	}

	[Fact]
	public void Legacy_settings_without_ui_theme_id_default_safely_and_theme_changes_never_break_pause_resume()
	{
		FsdSettings fresh = new FsdSettings();
		Assert.Equal(GuideTheme.DefaultId, fresh.UiThemeId);
		FsdSettingsValidator.ValidateOrThrow(fresh);

		const string legacyJson = """{"Farming":{"DungeonId":3,"Mode":3,"Preferences":{}}}""";
		FsdSettings legacy = JsonSerializer.Deserialize<FsdSettings>(legacyJson)!;
		Assert.Equal(GuideTheme.DefaultId, legacy.UiThemeId);
		Assert.False(legacy.UseFixedUiTheme);
		FsdSettingsValidator.ValidateOrThrow(legacy);

		// Switching between all 3 themes never invalidates a paused DeepProgression checkpoint.
		FarmingPlan pausedPlan = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false, true, true, false)
		{
			DungeonId = 3u
		};
		foreach (string themeId in new[] { GuideTheme.DefaultId, GuideTheme.PaperId, GuideTheme.BlockId, "invalid-future-id" })
		{
			legacy.UiThemeId = themeId;
			foreach (bool fixedTheme in new[] { true, false })
			{
				legacy.UseFixedUiTheme = fixedTheme;
				FsdSettingsValidator.ValidateOrThrow(legacy);
				ProgressionPauseValidationResult validation = ProgressionPauseResumePolicy.Validate(pausedPlan, legacy);
				Assert.True(validation.IsCompatible, validation.ErrorMessage);
			}
		}
	}
}
