using CommandLine;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.WPF.Flash;
using System;
using System.Threading.Tasks;
using System.Windows;

namespace Skua.WPF;

public sealed class SkuaStartupHandler : IDisposable
{
    private readonly IScriptInterface _bot;
    private readonly ISettingsService _settingsService;
    private readonly IThemeService _themeService;
    private ParserResult<SkuaOptions> _result;
    private string _scriptPath = string.Empty;
    private bool _disposed;

    public SkuaStartupHandler(string[] args, IScriptInterface bot, ISettingsService settingsService, IThemeService themeService)
    {
        _bot = bot;
        // Headless port: no 'requestLoadGame' / 'loadClient' Flash callback exists any more; the bridge emits 'loaded'.
        _result = Parser.Default.ParseArguments<SkuaOptions>(args);
        _settingsService = settingsService;
        _themeService = themeService;
    }

    private void StartScriptOnLoaded(string function, params object[] args)
    {
        if (function != "loaded")
            return;
        _bot.Flash.FlashCall -= StartScriptOnLoaded;
        if (!string.IsNullOrEmpty(_scriptPath))
            StrongReferenceMessenger.Default.Send<StartScriptMessage, int>(new(_scriptPath), (int)MessageChannels.ScriptStatus);
    }

    public bool Execute()
    {
        if (_result is null)
            return false;

        if (_result.Tag == ParserResultType.NotParsed)
        {
            MessageBox.Show($"Error while parsing command line arguments", "Cmd Args Error");
            return false;
        }

        SkuaOptions options = _result.Value;

        if (!string.IsNullOrEmpty(options.Username) && !string.IsNullOrEmpty(options.Password))
        {
            _bot.Servers.SetLoginInfo(options.Username, options.Password);
            if (_bot.Flash is FlashUtil headless)
            {
                // Login goes straight to the Node bridge; the bridge's 'loaded' callback initializes Skua and
                // (below) starts the requested script. Credentials are not logged.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var result = await headless.LoginAsync(options.Username, options.Password, options.Server);
                        string? error = result["error"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(error))
                            _bot.Log($"[Headless] login failed: {error}");
                    }
                    catch (Exception ex)
                    {
                        _bot.Log($"[Headless] login failed: {ex.Message}");
                    }
                });
            }
            else
            {
                _bot.Log("[Headless] command-line login needs the headless Flash bridge.");
            }
        }

        _scriptPath = options.Script ?? string.Empty;
        if (!string.IsNullOrEmpty(_scriptPath))
            _bot.Flash.FlashCall += StartScriptOnLoaded;

        if (!string.IsNullOrEmpty(options.GitHubToken))
            _settingsService.Set("UserGitHubToken", options.GitHubToken);

        if (!string.IsNullOrEmpty(options.UseTheme) && options.UseTheme != "no-theme")
            _themeService.SetCurrentTheme(ThemeItem.FromString(options.UseTheme));

        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _bot.Flash.FlashCall -= StartScriptOnLoaded;
        }
        catch { }

        GC.SuppressFinalize(this);
    }

    ~SkuaStartupHandler()
    {
        Dispose();
    }
}

public sealed class SkuaOptions
{
    [Option('u', "user", HelpText = "Username of the account to login when starting the app.")]
    public string Username { get; set; }

    [Option('p', "password", HelpText = "Password of the account to login when starting the app.")]
    public string Password { get; set; }

    [Option('s', "server", HelpText = "Server to login, will default to 'Twilly'", Default = "Twilly")]
    public string Server { get; set; }

    [Option("run-script", HelpText = "File path of a script to be started up after starting the app.")]
    public string Script { get; set; }

    [Option("use-theme")]
    public string UseTheme { get; set; }

    [Option("gh-token")]
    public string GitHubToken { get; set; }
}