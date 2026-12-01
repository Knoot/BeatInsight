#if BEATINSIGHT_GAME_1_44_1
using HarmonyLib;

namespace BeatInsight.Mod;

// These settings no longer publish change events. Coalesce their mutations
// into one cached menu redraw, without re-analyzing maps or retaining listeners.
[HarmonyPatch(typeof(ColorSchemesSettings),"set_overrideDefaultColors")]
internal static class PaletteOverridePatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(ColorSchemesSettings),"set_selectedColorSchemeId")]
internal static class PaletteSelectionPatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(ColorSchemesSettings),"set_colorOverrideType")]
internal static class PaletteOverrideTypePatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(ColorSchemesSettings),"SetColorSchemeForId")]
internal static class PaletteEditPatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(OverrideEnvironmentSettings),"set_overrideEnvironments")]
internal static class EnvironmentOverridePatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(OverrideEnvironmentSettings),"SetEnvironmentInfoForType")]
internal static class EnvironmentSelectionPatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(PlayerData),"set_colorSchemesSettings")]
internal static class PaletteSettingsReplacementPatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}

[HarmonyPatch(typeof(PlayerData),"set_overrideEnvironmentSettings")]
internal static class EnvironmentSettingsReplacementPatch
{[HarmonyPostfix] static void Postfix()=>MenuUI.PaletteSettingsChanged();}
#endif
