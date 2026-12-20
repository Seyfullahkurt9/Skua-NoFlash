using CommunityToolkit.Mvvm.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.WPF.Flash;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;

namespace Skua.WPF.UserControls;

/// <summary>
/// Headless replacement for the Flash game canvas: login panel when disconnected, then a tabbed workspace with
/// Seraph's admin dashboard (WebView2) and the native Live Room tactical view.
/// </summary>
public partial class HeadlessCanvasView : UserControl
{
    private readonly IScriptInterface? _bot;
    private readonly ISettingsService? _settings;
    private readonly ILogService? _logger;
    private readonly FlashUtil? _flash;
    private readonly HeadlessBridgeClient? _bridge;
    private Dictionary<string, AccountData> _savedAccounts = new();

    private readonly string _adminUrl;
    private readonly DispatcherTimer _adminTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _adminInitTried;
    private string? _adminInitError;
    private bool _adminProbing;
    private bool _adminNavigated;

    public HeadlessCanvasView()
    {
        InitializeComponent();
        _bot = Ioc.Default.GetService<IScriptInterface>();
        _settings = Ioc.Default.GetService<ISettingsService>();
        _logger = Ioc.Default.GetService<ILogService>();
        _flash = _bot?.Flash as FlashUtil;
        _bridge = _flash?.Bridge;

        int port = int.TryParse(Environment.GetEnvironmentVariable("SERAPH_ADMIN_PORT"), out int p) && p > 0 ? p : 47180;
        _adminUrl = $"http://localhost:{port}/";
        AdminUrlText.Text = _adminUrl;

        if (_bridge is not null)
        {
            _bridge.LogReceived += OnBridgeLog;
            _bridge.ConnectionChanged += OnBridgeConnectionChanged;
            _bridge.EngineEvent += OnBridgeEvent;
        }
        _adminTimer.Tick += (_, _) =>
        {
            if (CanvasTabs.SelectedIndex == 0)
                _ = RefreshAdminAsync();
        };
        Loaded += OnLoaded;
    }

    /// <summary>Updates the login status line.</summary>
    public void SetStatus(string text)
    {
        if (Dispatcher.CheckAccess())
            StatusText.Text = text;
        else
            _ = Dispatcher.InvokeAsync(() => StatusText.Text = text);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _flash?.InitializeFlash();
        LoadSavedAccounts();
        _ = LoadServersAsync();
    }

    private void LoadSavedAccounts()
    {
        _savedAccounts = _settings?.Get<Dictionary<string, AccountData>>("ManagedAccounts") ?? new();
        SavedAccountBox.Items.Clear();
        SavedAccountBox.Items.Add("(new account)");
        foreach (string name in _savedAccounts.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            SavedAccountBox.Items.Add(name);
        SavedAccountBox.SelectedIndex = 0;
    }

    private void SavedAccountBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SavedAccountBox.SelectedIndex <= 0 || SavedAccountBox.SelectedItem is not string name)
            return;
        if (!_savedAccounts.TryGetValue(name, out AccountData? acc))
            return;
        UsernameBox.Text = name;
        PasswordBox.Password = acc.Password ?? string.Empty;
    }

    private async Task LoadServersAsync()
    {
        List<string> names = new();
        try
        {
            if (_bot is not null)
            {
                var servers = await _bot.Servers.GetServers();
                names.AddRange(servers.Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name)).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase));
            }
        }
        catch
        {
            /* offline: fall back to the default server name */
        }
        if (names.Count == 0)
            names.Add("Twilly");
        if (ServerBox.Dispatcher.CheckAccess())
        {
            string? current = ServerBox.Text;
            ServerBox.Items.Clear();
            foreach (string n in names)
                ServerBox.Items.Add(n);
            ServerBox.Text = !string.IsNullOrWhiteSpace(current) && names.Contains(current, StringComparer.OrdinalIgnoreCase)
                ? current
                : names.Contains("Twilly", StringComparer.OrdinalIgnoreCase) ? "Twilly" : names[0];
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_flash is null)
        {
            ErrorText.Text = "Flash bridge is not available.";
            return;
        }
        string user = UsernameBox.Text?.Trim() ?? string.Empty;
        string pass = PasswordBox.Password ?? string.Empty;
        string server = string.IsNullOrWhiteSpace(ServerBox.Text) ? "Twilly" : ServerBox.Text.Trim();
        if (user.Length == 0 || pass.Length == 0)
        {
            ErrorText.Text = "Enter a username and password.";
            return;
        }

        ConnectButton.IsEnabled = false;
        ErrorText.Text = string.Empty;
        StatusText.Text = "Connecting...";
        try
        {
            // In-memory only: lets Skua's Servers.Relogin work from scripts. Never logged.
            _bot?.Servers.SetLoginInfo(user, pass);
            JObject result = await _flash.LoginAsync(user, pass, server);
            string? error = result["error"]?.ToString();
            if (!string.IsNullOrWhiteSpace(error))
            {
                ErrorText.Text = error;
                StatusText.Text = "Login failed.";
                return;
            }

            if (RememberBox.IsChecked == true)
            {
                _savedAccounts[user] = new AccountData { DisplayName = user, Password = pass, Tags = new() };
                _settings?.Set("ManagedAccounts", _savedAccounts);
            }
            PasswordBox.Password = string.Empty;
            StatusText.Text = "Connected.";
            ShowConnected();
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            StatusText.Text = "Login failed.";
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private void ShowConnected()
    {
        LoginPanel.Visibility = Visibility.Collapsed;
        ConnectedPanel.Visibility = Visibility.Visible;
        LiveRoom.Start();
        _adminTimer.Start();
        CanvasTabs.SelectedIndex = 1;
    }

    private void OnBridgeConnectionChanged(bool connected, string? reason)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!connected)
            {
                LiveRoom.Stop();
                _adminTimer.Stop();
                if (reason is not null)
                {
                    StatusText.Text = reason;
                    if (ConnectedPanel.Visibility != Visibility.Visible)
                        ErrorText.Text = reason;
                }
            }
            else if (ConnectedPanel.Visibility == Visibility.Visible)
            {
                LiveRoom.Start();
                _adminTimer.Start();
            }
        });
    }

    private void OnBridgeLog(string kind, string message)
    {
        if (kind != "error")
            return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (ConnectedPanel.Visibility != Visibility.Visible)
                StatusText.Text = message;
        });
    }

    private void OnBridgeEvent(JObject msg)
    {
        string name = (string?)msg["e"] ?? string.Empty;
        if (name != "status" && name != "ready")
            return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (name == "status" && ConnectedPanel.Visibility == Visibility.Visible && _bridge is { IsRunning: true })
            {
                JObject? d = msg["d"] as JObject;
                if (d is not null && d["connected"]?.Value<bool>() == false)
                    StatusText.Text = "Disconnected.";
            }
        });
    }

    // ---- Party / Hub tab (Seraph admin dashboard) ----
    private void LiveRoom_HubRequested()
    {
        if (ConnectedPanel.Visibility == Visibility.Visible)
            CanvasTabs.SelectedIndex = 0;
    }

    private void BackToRoom_Click(object sender, RoutedEventArgs e)
    {
        CanvasTabs.SelectedIndex = 1;
        if (ConnectedPanel.Visibility == Visibility.Visible)
            LiveRoom.Start();
    }

    private void CanvasTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CanvasTabs.SelectedIndex == 0)
            _ = RefreshAdminAsync();
        else if (CanvasTabs.SelectedIndex == 1 && ConnectedPanel.Visibility == Visibility.Visible)
            LiveRoom.Start();
    }

    private async Task RefreshAdminAsync(bool force = false)
    {
        if (_adminProbing)
            return;
        _adminProbing = true;
        try
        {
            bool up = await ProbeAdminAsync();
            if (!up)
            {
                ShowAdminUnavailable($"No Seraph admin server answered on {_adminUrl} (start app/headless.js or set SERAPH_ADMIN_PORT).");
                return;
            }
            if (_adminInitError is not null && !force)
            {
                ShowAdminUnavailable(_adminInitError);
                return;
            }
            await EnsureWebViewAsync();
            if (_adminInitError is not null)
            {
                ShowAdminUnavailable(_adminInitError);
                return;
            }
            AdminUnavailable.Visibility = Visibility.Collapsed;
            AdminWebView.Visibility = Visibility.Visible;
            if (!_adminNavigated || AdminWebView.Source is null)
            {
                _adminNavigated = true;
                AdminWebView.Source = new Uri(_adminUrl);
            }
        }
        finally
        {
            _adminProbing = false;
        }
    }

    private static readonly HttpClient ProbeClient = new() { Timeout = TimeSpan.FromSeconds(2) };

    private async Task<bool> ProbeAdminAsync()
    {
        try
        {
            using HttpResponseMessage resp = await ProbeClient.GetAsync(_adminUrl);
            return true; // any HTTP answer (including 401/login) means the admin server is up
        }
        catch
        {
            return false;
        }
    }

    private async Task EnsureWebViewAsync()
    {
        if (_adminInitTried)
            return;
        _adminInitTried = true;
        try
        {
            string udf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skua", "WebView2");
            Directory.CreateDirectory(udf);
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, udf);
            await AdminWebView.EnsureCoreWebView2Async(env);
            AdminWebView.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess)
                {
                    _adminNavigated = false;
                    ShowAdminUnavailable($"WebView2 navigation failed: {args.WebErrorStatus}");
                }
            };
            _adminInitError = null;
        }
        catch (Exception ex)
        {
            _adminInitError = $"WebView2 could not start: {ex.Message}";
            _logger?.FlashLog($"[admin] {_adminInitError}");
        }
    }

    private void ShowAdminUnavailable(string detail)
    {
        AdminUnavailable.Visibility = Visibility.Visible;
        AdminWebView.Visibility = Visibility.Collapsed;
        AdminDetailText.Text = detail;
    }

    private void AdminRetry_Click(object sender, RoutedEventArgs e)
    {
        _adminInitError = null;
        _adminInitTried = false;
        _adminNavigated = false;
        _ = RefreshAdminAsync(force: true);
    }

    private void AdminOpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_adminUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger?.FlashLog($"[admin] could not open browser: {ex.Message}");
        }
    }
}
