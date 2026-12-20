using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;

namespace Skua.WPF.Flash;

/// <summary>
/// Line-JSON IPC to seraph/app/wpf-bridge.js (one Node process per WPF window). This is the host side of Seraph's
/// protocol, reversed: WPF sends Flash calls ({t:"c"}) and commands ({t:"cmd"}), the bridge answers ({t:"r"}) and
/// pushes Flash callbacks ({t:"f"}), state revisions ({t:"v"}), mirror values ({t:"m"}) and logs/events.
///
/// Passwords and raw login frames are never logged here: outgoing requests are not logged at all, incoming lines
/// are only summarized (bad lines are reported by length, never by content).
/// </summary>
public sealed class HeadlessBridgeClient : IDisposable
{
    private readonly ILogService _logger;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<long, Pending> _pending = new();
    private BlockingCollection<JObject> _events = new(new ConcurrentQueue<JObject>(), 20000);
    private Process? _proc;
    private StreamWriter? _stdin;
    private Thread? _reader;
    private Thread? _dispatch;
    private long _nextId;
    private int _disposed;
    private static readonly UTF8Encoding Utf8 = new(false);

    public HeadlessBridgeClient(ILogService logger)
    {
        _logger = logger;
    }

    /// <summary>A Flash callback from the bridge (pext, packet, packetFromServer, loaded, dropsRejected, ...).</summary>
    public event Action<string, object?[]>? FlashEvent;
    /// <summary>An ev frame from the bridge (ready, status, error, ...).</summary>
    public event Action<JObject>? EngineEvent;
    /// <summary>A log frame from the bridge; kind is state/error/debug/script/stderr.</summary>
    public event Action<string, string>? LogReceived;
    /// <summary>Bridge process started (true) or exited (false).</summary>
    public event Action<bool, string?>? ConnectionChanged;

    public bool IsRunning => _proc is { HasExited: false };
    public bool IsReady { get; private set; }
    public string? FixesDir { get; private set; }
    public string? ScriptsDir { get; private set; }
    public string? SeraphRoot { get; private set; }
    public string? BridgeJs { get; private set; }
    public string? LastError { get; private set; }

    public long Calls;
    /// <summary>Incremented for callbacks that are not combat-only (same meaning as Seraph's Ipc.PacketGen).</summary>
    public long PacketGen;
    /// <summary>Big-structure revisions pushed by the bridge ({t:"v"}).</summary>
    public readonly ConcurrentDictionary<string, long> Revs = new(StringComparer.Ordinal);
    /// <summary>Polled values pushed by the bridge ({t:"m"}).</summary>
    public readonly ConcurrentDictionary<string, string?> Mirror = new(StringComparer.Ordinal);
    public volatile bool RevsOn;
    public volatile bool MirrorOn;

    private sealed class Pending
    {
        public readonly ManualResetEventSlim Done = new(false);
        public JToken? Value;
    }

    /// <summary>
    /// Resolve the Node executable. A portable package ships node\node.exe next to the app;
    /// an explicit SERAPH_NODE always wins, then the bundled copy, then PATH.
    /// </summary>
    private static string ResolveNodeExecutable()
    {
        if (Environment.GetEnvironmentVariable("SERAPH_NODE") is { Length: > 0 } configured)
            return configured;

        string baseDir = AppContext.BaseDirectory;
        string bundled = Path.Combine(baseDir, "node", "node.exe");
        if (File.Exists(bundled))
            return bundled;

        string flat = Path.Combine(baseDir, "node.exe");
        if (File.Exists(flat))
            return flat;

        return "node";
    }

    /// <summary>Starts the Node bridge once. Returns false and logs the reason when it cannot start.</summary>
    public bool Start()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return false;
        if (IsRunning)
            return true;

        string? bridge = HeadlessEnvironment.FindBridgeJs();
        if (bridge is null)
        {
            Fail("wpf-bridge.js not found. Set SERAPH_BRIDGE_JS or launch from a checkout that has seraph/app/wpf-bridge.js.");
            return false;
        }
        BridgeJs = bridge;

        string node = ResolveNodeExecutable();
        string appDir = Path.GetDirectoryName(bridge)!;
        ProcessStartInfo psi = new()
        {
            FileName = node,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = appDir,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        psi.ArgumentList.Add(bridge);
        if (string.IsNullOrWhiteSpace(psi.Environment["SERAPH_APP"]))
            psi.Environment["SERAPH_APP"] = appDir;
        if (string.IsNullOrWhiteSpace(psi.Environment["SERAPH_ROOT"]))
            psi.Environment["SERAPH_ROOT"] = HeadlessEnvironment.SeraphRoot;
        if (string.IsNullOrWhiteSpace(psi.Environment["SERAPH_SCRIPTS"]))
            psi.Environment["SERAPH_SCRIPTS"] = HeadlessEnvironment.ScriptsDir;

        try
        {
            _proc = Process.Start(psi);
        }
        catch (Exception e)
        {
            Fail($"could not start the Node bridge ('{node}'): {e.Message}");
            return false;
        }
        if (_proc is null)
        {
            Fail("could not start the Node bridge");
            return false;
        }

        _stdin = _proc.StandardInput;
        _stdin.AutoFlush = true;
        _stdin.NewLine = "\n";
        LastError = null;
        IsReady = false;
        Revs.Clear();
        Mirror.Clear();
        RevsOn = false;
        MirrorOn = false;
        _events = new BlockingCollection<JObject>(new ConcurrentQueue<JObject>(), 20000);
        foreach (long id in _pending.Keys)
            _pending.TryRemove(id, out _);

        _dispatch = new Thread(DispatchLoop) { IsBackground = true, Name = "Bridge events" };
        _dispatch.Start();
        _reader = new Thread(() => ReadLoop(_proc)) { IsBackground = true, Name = "Bridge reader" };
        _reader.Start();
        _proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                PublishLog("stderr", e.Data);
        };
        _proc.BeginErrorReadLine();

        _logger.FlashLog($"[bridge] started {Path.GetFileName(bridge)} (pid {_proc.Id})");
        ConnectionChanged?.Invoke(true, null);
        return true;
    }

    private void Fail(string message)
    {
        LastError = message;
        _logger.FlashLog($"[bridge] {message}");
        ConnectionChanged?.Invoke(false, message);
    }

    private void ReadLoop(Process proc)
    {
        try
        {
            string? line;
            while ((line = proc.StandardOutput.ReadLine()) is not null)
            {
                if (line.Length == 0)
                    continue;
                JObject msg;
                try
                {
                    msg = JObject.Parse(line);
                }
                catch
                {
                    // Never echo a raw line: it could carry a login response.
                    PublishLog("debug", $"bridge sent an unreadable line ({line.Length} chars)");
                    continue;
                }

                string t = (string?)msg["t"] ?? "";
                if (t == "v")
                {
                    if (msg["r"] is JObject revs)
                        foreach (JProperty p in revs.Properties())
                            Revs[p.Name] = (long)p.Value;
                    RevsOn = true;
                }
                else if (t == "m")
                {
                    if (msg["v"] is JObject vals)
                        foreach (JProperty p in vals.Properties())
                            Mirror[p.Name] = p.Value.Type == JTokenType.Null ? null : (string?)p.Value;
                    if (msg["unset"] is JArray unset)
                        foreach (JToken k in unset)
                            Mirror.TryRemove((string)k!, out _);
                    MirrorOn = true;
                }
                else if (t == "r")
                {
                    long id = msg["i"]?.Value<long>() ?? -1;
                    if (_pending.TryRemove(id, out Pending? p))
                    {
                        p.Value = msg["v"];
                        p.Done.Set();
                    }
                }
                else if (t == "log")
                {
                    PublishLog((string?)msg["k"] ?? "debug", (string?)msg["m"] ?? "");
                }
                else if (t == "ev")
                {
                    HandleEvent(msg);
                }
                else if (t == "f")
                {
                    if ((string?)msg["k"] != "c")
                        Interlocked.Increment(ref PacketGen);
                    _events.TryAdd(msg);
                }
            }
        }
        catch
        {
            /* stdout closed */
        }
        OnProcessEnded(proc);
    }

    private void HandleEvent(JObject msg)
    {
        string name = (string?)msg["e"] ?? "";
        if (name == "ready")
        {
            JObject? d = msg["d"] as JObject;
            FixesDir = (string?)d?["fixesDir"];
            ScriptsDir = (string?)d?["scriptsDir"];
            SeraphRoot = (string?)d?["root"];
            if (!string.IsNullOrWhiteSpace(FixesDir))
                Environment.SetEnvironmentVariable("SERAPH_FIXES_DIR", FixesDir);
            if (!string.IsNullOrWhiteSpace(ScriptsDir))
                Environment.SetEnvironmentVariable("SERAPH_SCRIPTS", ScriptsDir);
            IsReady = true;
            _logger.FlashLog($"[bridge] ready (fixes: {FixesDir ?? "none"})");
        }
        else if (name == "status")
        {
            // A new login/session started: drop cached Flash answers so the next read comes from the new model.
            Revs.Clear();
            Mirror.Clear();
            RevsOn = false;
            MirrorOn = false;
            Interlocked.Increment(ref PacketGen);
        }
        else if (name == "error" || name == "fatal")
        {
            string message = (string?)msg["d"]?["message"] ?? "bridge error";
            PublishLog("error", message);
        }
        EngineEvent?.Invoke(msg);
    }

    private void OnProcessEnded(Process proc)
    {
        if (!ReferenceEquals(proc, _proc))
            return;
        IsReady = false;
        foreach (Pending p in _pending.Values)
            p.Done.Set();
        _pending.Clear();
        try { _events.CompleteAdding(); } catch { /* already completed */ }
        string? exit = null;
        try { exit = proc.HasExited ? $"exit code {proc.ExitCode}" : null; } catch { /* disposed */ }
        LastError = "the Node bridge exited" + (exit is null ? "" : $" ({exit})");
        _logger.FlashLog($"[bridge] {LastError}");
        ConnectionChanged?.Invoke(false, LastError);
    }

    private void DispatchLoop()
    {
        try
        {
            foreach (JObject msg in _events.GetConsumingEnumerable())
            {
                try
                {
                    if ((string?)msg["t"] == "f")
                    {
                        string name = (string?)msg["f"] ?? "";
                        object?[] args = (msg["a"] as JArray)?.Select(ToPlain).ToArray() ?? Array.Empty<object?>();
                        FlashEvent?.Invoke(name, args);
                    }
                }
                catch (Exception e)
                {
                    PublishLog("debug", $"bridge callback failed: {e.Message}");
                }
            }
        }
        catch (ObjectDisposedException) { /* shutting down */ }
    }

    private static object? ToPlain(JToken t) => t.Type switch
    {
        JTokenType.String => (string?)t,
        JTokenType.Integer => (long)t switch { var v when v is >= int.MinValue and <= int.MaxValue => (object)(int)v, var v => v },
        JTokenType.Float => (double)t,
        JTokenType.Boolean => (bool)t,
        JTokenType.Null or JTokenType.Undefined => null,
        _ => t.ToString(Formatting.None),
    };

    private void PublishLog(string kind, string message)
    {
        if (kind == "debug")
            _logger.DebugLog($"[bridge] {message}");
        else if (kind == "stderr")
            _logger.DebugLog($"[bridge stderr] {message}");
        else if (kind == "error")
            _logger.FlashLog($"[bridge] ERROR {message}");
        else
            _logger.FlashLog($"[bridge] {message}");
        LogReceived?.Invoke(kind, message);
    }

    /// <summary>Writes one JSON line to the bridge. Never logs the payload.</summary>
    public void Send(JObject msg)
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsRunning || _stdin is null)
            return;
        string line = msg.ToString(Formatting.None);
        lock (_writeLock)
        {
            try
            {
                _stdin.Write(line);
                _stdin.Write('\n');
                _stdin.Flush();
            }
            catch
            {
                /* bridge went away; the reader thread reports it */
            }
        }
    }

    /// <summary>A blocking request to the bridge. Returns null on timeout or when the bridge is gone.</summary>
    public JToken? Request(JObject body, int timeoutMs = 15000)
    {
        if (!IsRunning || _stdin is null)
            return null;
        long id = Interlocked.Increment(ref _nextId);
        Pending p = new();
        _pending[id] = p;
        body["i"] = id;
        Send(body);
        Interlocked.Increment(ref Calls);
        if (!p.Done.Wait(timeoutMs))
        {
            _pending.TryRemove(id, out _);
            return null;
        }
        return p.Value;
    }

    public JToken? Command(string op, JObject? args = null, int timeoutMs = 120000)
    {
        JObject body = args ?? new JObject();
        body["t"] = "cmd";
        body["op"] = op;
        return Request(body, timeoutMs);
    }

    /// <summary>Logs in a character through the bridge. The password is only sent over the pipe, never logged.</summary>
    public async Task<JObject> LoginAsync(string username, string password, string? server, int timeoutMs = 120000)
    {
        if (!Start())
            return new JObject { ["error"] = LastError ?? "bridge is not available" };
        JObject args = new()
        {
            ["username"] = username,
            ["password"] = password,
        };
        if (!string.IsNullOrWhiteSpace(server))
            args["server"] = server;
        JToken? r = await Task.Run(() => Command("login", args, timeoutMs)).ConfigureAwait(false);
        return r as JObject ?? new JObject { ["error"] = "the bridge did not answer the login" };
    }

    public void Logout()
    {
        if (IsRunning)
            Command("logout", null, 15000);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            if (IsRunning)
                Send(new JObject { ["t"] = "cmd", ["op"] = "exit" });
        }
        catch { /* going away */ }
        try { _stdin?.Close(); } catch { /* going away */ }
        Process? proc = _proc;
        _proc = null;
        _stdin = null;
        if (proc is not null)
        {
            try
            {
                if (!proc.WaitForExit(1500))
                    proc.Kill(true);
            }
            catch { /* already gone */ }
            try { proc.Dispose(); } catch { /* already disposed */ }
        }
        try { _events.CompleteAdding(); } catch { /* already completed */ }
        foreach (Pending p in _pending.Values)
            p.Done.Set();
        _pending.Clear();
        FlashEvent = null;
        EngineEvent = null;
        LogReceived = null;
        ConnectionChanged = null;
    }
}

/// <summary>Snapshot returned by the bridge's getBridgeSnapshot call (world/party data Skua.Core does not expose).</summary>
public sealed class BridgeSnapshot
{
    [JsonProperty("connected")] public bool Connected { get; set; }
    [JsonProperty("username")] public string Username { get; set; } = string.Empty;
    [JsonProperty("serverName")] public string ServerName { get; set; } = string.Empty;
    [JsonProperty("mapName")] public string MapName { get; set; } = string.Empty;
    [JsonProperty("cell")] public string Cell { get; set; } = string.Empty;
    [JsonProperty("pad")] public string Pad { get; set; } = string.Empty;
    [JsonProperty("partyMembers")] public List<string> PartyMembers { get; set; } = new();
    [JsonProperty("classes")] public Dictionary<string, string> Classes { get; set; } = new();
}
