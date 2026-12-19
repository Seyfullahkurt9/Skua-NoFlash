using System.Reflection;

namespace Skua.Core.Models;

public static class ClientFileSources
{
    public static string AssemblyVersion { get; } = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.0.0.0";
    // Seraph patch: SKUA_DIR / SKUA_SCRIPTS_DIR let every character have its own data folder over one shared script library.
    public static string SkuaDIR { get; } = Environment.GetEnvironmentVariable("SKUA_DIR") is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skua");
    public static string SkuaSettingsDIR { get; } = Path.Combine(SkuaDIR, "Skua.settings.json");
    public static string SkuaScriptsDIR { get; } = Environment.GetEnvironmentVariable("SKUA_SCRIPTS_DIR") is { Length: > 0 } s ? s : Path.Combine(SkuaDIR, "Scripts");
    public static string SkuaThemesDIR { get; } = Path.Combine(SkuaDIR, "themes");
    // Seraph patch: SKUA_OPTIONS_DIR shares one options folder between characters, as one Skua install would (army sync files live there).
    public static string SkuaOptionsDIR { get; } = Environment.GetEnvironmentVariable("SKUA_OPTIONS_DIR") is { Length: > 0 } o ? o : Path.Combine(SkuaDIR, "options");
    public static string SkuaPluginsDIR { get; } = Path.Combine(SkuaDIR, "plugins");
    public static string SkuaAdvancedSkillsFile { get; } = Path.Combine(SkuaDIR, "AdvancedSkills.json");
    public static string SkuaQuestsFile { get; } = Path.Combine(SkuaDIR, "QuestData.json");
    public static string SkuaScriptsCommitFile { get; } = Path.Combine(SkuaDIR, "scripts-commit.txt");
    public static string SkuaJunkItemsFile { get; } = Path.Combine(SkuaScriptsDIR, "JunkItems.json");
}
