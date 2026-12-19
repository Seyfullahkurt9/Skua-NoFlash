using Skua.Core.Models;
using System.Reflection;
using System.Runtime.Loader;

namespace Skua.Core;

public class ScriptLoadContext : AssemblyLoadContext
{
    private static readonly string _cacheDirectory = Path.Combine(ClientFileSources.SkuaScriptsDIR, "Cached-Scripts");
    private volatile bool _isUnloading;

    public ScriptLoadContext() : base(isCollectible: true)
    {
        Unloading += context => _isUnloading = true;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name == null)
            return null;

        if (!Directory.Exists(_cacheDirectory))
            return null;

        if (_isUnloading)
            return null;

        try
        {
            return Default.LoadFromAssemblyName(assemblyName);
        }
        catch
        {
        }

        if (_isUnloading)
            return null;

        string[] matchingFiles = Directory.GetFiles(_cacheDirectory, $"*-{assemblyName.Name}.dll");
        // Seraph patch 20: no file at all can mean another engine deleted the old version and is still compiling the new
        // one (a few seconds): wait up to 15 s for it instead of failing the script at once.
        for (int wait = 0; matchingFiles.Length == 0 && wait < 60 && !_isUnloading; wait++)
        {
            Thread.Sleep(250);
            matchingFiles = Directory.GetFiles(_cacheDirectory, $"*-{assemblyName.Name}.dll");
        }

        if (matchingFiles.Length > 0)
        {
            string latestFile = matchingFiles.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();

            if (!File.Exists(latestFile))
                return null;

            // Seraph patch 18: another engine rewrites this cache file at the same moment (seven engines share one
            // Cached-Scripts folder): a sharing violation or a half-written file made the load fail silently and the script
            // died with "Could not load file or assembly 'DragonOfTime'" (laptop, 2026-10-25, 4x). Read it shared and retry.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (attempt > 0)
                {
                    Thread.Sleep(250);
                    if (_isUnloading || !File.Exists(latestFile))
                        return null;
                }
                try
                {
                    using FileStream stream = new(latestFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return LoadFromStream(stream);
                }
                catch
                {
                }
            }
            return null;
        }

        return null;
    }
}