using System;
using System.IO;

namespace Skua.WPF.Flash;

/// <summary>
/// Locates the Seraph app/bridge and prepares the environment variables Skua.Core reads (SKUA_SCRIPTS_DIR,
/// SERAPH_FIXES_DIR, ...) before any Skua.Core static is touched. Used by App startup and HeadlessBridgeClient.
/// </summary>
public static class HeadlessEnvironment
{
    public static string? FindBridgeJs()
    {
        string? direct = Environment.GetEnvironmentVariable("SERAPH_BRIDGE_JS");
        if (!string.IsNullOrWhiteSpace(direct) && File.Exists(direct))
            return Path.GetFullPath(direct);

        string? app = Environment.GetEnvironmentVariable("SERAPH_APP");
        if (!string.IsNullOrWhiteSpace(app))
        {
            string p = Path.Combine(app, "wpf-bridge.js");
            if (File.Exists(p))
                return Path.GetFullPath(p);
        }

        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(start))
                continue;
            DirectoryInfo? dir = new DirectoryInfo(start);
            for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "seraph", "app", "wpf-bridge.js");
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
                if (string.Equals(dir.Name, "app", StringComparison.OrdinalIgnoreCase))
                {
                    string here = Path.Combine(dir.FullName, "wpf-bridge.js");
                    if (File.Exists(here))
                        return Path.GetFullPath(here);
                }
            }
        }
        return null;
    }

    public static string SeraphRoot =>
        Environment.GetEnvironmentVariable("SERAPH_ROOT") is { Length: > 0 } r
            ? r
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "seraph");

    public static string ScriptsDir =>
        Environment.GetEnvironmentVariable("SERAPH_SCRIPTS") is { Length: > 0 } s
            ? s
            : Path.Combine(SeraphRoot, "Scripts");

    /// <summary>
    /// Sets the shared paths at process start. Must run before the first Skua.Core type that reads
    /// ClientFileSources (the static properties capture the environment once).
    /// </summary>
    public static void Configure()
    {
        string root = SeraphRoot;
        string scripts = ScriptsDir;
        string? bridge = FindBridgeJs();

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SERAPH_ROOT")))
            Environment.SetEnvironmentVariable("SERAPH_ROOT", root);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SERAPH_SCRIPTS")))
            Environment.SetEnvironmentVariable("SERAPH_SCRIPTS", scripts);

        if (bridge != null)
        {
            string appDir = Path.GetDirectoryName(bridge)!;
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SERAPH_APP")))
                Environment.SetEnvironmentVariable("SERAPH_APP", appDir);
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKUA_SCRIPTS_DIR")))
                Environment.SetEnvironmentVariable("SKUA_SCRIPTS_DIR", scripts);
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKUA_OPTIONS_DIR")))
                Environment.SetEnvironmentVariable("SKUA_OPTIONS_DIR", Path.Combine(root, "skua-options"));
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SERAPH_FIXES_DIR")))
            {
                string live = Path.Combine(root, "script-fixes-live");
                string shipped = Path.Combine(appDir, "script-fixes");
                Environment.SetEnvironmentVariable("SERAPH_FIXES_DIR", Directory.Exists(live) ? live : shipped);
            }
        }

        SeedSkuaFiles(root, scripts);
    }

    // Skua's ClientFilesService.CreateFiles() creates a missing AdvancedSkills.json / QuestData.json with File.Create
    // and never closes the handle; the skill container then opens the same file. Seed them from the script library
    // first, the same way Seraph's engine host does.
    private static void SeedSkuaFiles(string root, string scripts)
    {
        try
        {
            string skuaDir = Environment.GetEnvironmentVariable("SKUA_DIR") is { Length: > 0 } d
                ? d
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skua");
            Directory.CreateDirectory(skuaDir);
            (string Target, string Source)[] seeds =
            {
                (Path.Combine(skuaDir, "AdvancedSkills.json"), Path.Combine(scripts, "Skills", "AdvancedSkills.json")),
                (Path.Combine(skuaDir, "QuestData.json"), Path.Combine(scripts, "QuestData.json")),
            };
            foreach ((string target, string source) in seeds)
            {
                if (File.Exists(target))
                    continue;
                try
                {
                    if (File.Exists(source))
                        File.Copy(source, target);
                    else
                        File.WriteAllText(target, "[]");
                }
                catch (IOException) { /* another process seeded it first */ }
            }
        }
        catch (Exception)
        {
            /* seeding is best effort; Skua copes without it */
        }
    }
}
