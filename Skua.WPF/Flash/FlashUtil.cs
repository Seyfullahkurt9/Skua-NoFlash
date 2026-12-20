using CommunityToolkit.Mvvm.Messaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Skua.WPF.Flash;

/// <summary>
/// Headless replacement for Skua's Shockwave Flash ActiveX wrapper.
///
/// Ported from Seraph's engine/host/IpcFlashUtil.cs: every Flash call is answered by the Node bridge
/// (seraph/app/wpf-bridge.js) from the HeadlessClient/SwfWorld model, with the same polling, stable-read,
/// revision and mirror caches. Errors (including unsupported swfworld calls) are logged clearly and throttled
/// per call signature; passwords are redacted from error messages and never logged.
/// </summary>
public class FlashUtil : IFlashUtil
{
    private readonly HeadlessBridgeClient _bridge;
    private readonly Lazy<IScriptManager> _manager;
    private readonly ILogService _logger;

    public event FlashCallHandler? FlashCall;

    public FlashUtil(HeadlessBridgeClient bridge, Lazy<IScriptManager> manager, ILogService logger)
    {
        _bridge = bridge;
        _manager = manager;
        _logger = logger;
        _bridge.FlashEvent += OnBridgeFlashEvent;
        _bridge.ConnectionChanged += OnBridgeConnectionChanged;
        _bridge.EngineEvent += OnBridgeEngineEvent;
    }

    /// <summary>True while the Node bridge process is alive.</summary>
    public bool IsConnected => _bridge.IsRunning;

    public HeadlessBridgeClient Bridge => _bridge;

    public void InitializeFlash()
    {
        _bridge.Start();
    }

    public Task<JObject> LoginAsync(string username, string password, string? server)
        => _bridge.LoginAsync(username, password, server);

    public void Logout() => _bridge.Logout();

    public BridgeSnapshot? GetBridgeSnapshot()
    {
        try
        {
            string? json = Call("getBridgeSnapshot");
            return string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<BridgeSnapshot>(json);
        }
        catch
        {
            return null;
        }
    }

    private void OnBridgeConnectionChanged(bool connected, string? reason)
    {
        ClearCaches();
        if (!connected && reason is not null)
            _logger.FlashLog($"[bridge] {reason}");
    }

    private void OnBridgeEngineEvent(JObject msg)
    {
        if ((string?)msg["e"] == "ready")
            ClearCaches();
    }

    private void OnBridgeFlashEvent(string name, object?[] args)
    {
        // Local drop rejection: the bridge closed these drop popups in its pending list. ScriptDrop forgets a drop
        // on ItemPickedUpMessage (its only subscriber), so send that per exact item ID. Ordering is preserved by the
        // single bridge pipe: a drop that arrives after the reject is forwarded after this callback.
        if (name == "dropsRejected")
        {
            foreach (object? o in args)
            {
                int id;
                try { id = Convert.ToInt32(o, CultureInfo.InvariantCulture); }
                catch { continue; }
                if (id > 0)
                    StrongReferenceMessenger.Default.Send<ItemPickedUpMessage, int>(new ItemPickedUpMessage(id), (int)MessageChannels.GameEvents);
            }
            return;
        }
        if (name == "loaded")
            ClearCaches();
        FlashCallHandler? subscribers = FlashCall;
        if (subscribers is null)
            return;
        // One throwing subscriber must not hide the call from the rest (upstream FlashUtil.CallHandler).
        foreach (FlashCallHandler handler in subscribers.GetInvocationList().Cast<FlashCallHandler>())
        {
            try
            {
                handler(name, args!);
            }
            catch (Exception ex)
            {
                StrongReferenceMessenger.Default.Send<FlashErrorMessage>(new(ex, name, args!));
            }
        }
    }

    public void ClearCaches()
    {
        Interlocked.Increment(ref _gen);
        _polled.Clear();
        _stable.Clear();
        _revCache.Clear();
        _parsed.Clear();
    }

    // ---- caches ported from Seraph's IpcFlashUtil (same keys, same semantics) ----
    private static readonly HashSet<string> Polled = new(StringComparer.Ordinal)
    {
        "isLoggedIn|", "isNull|world", "isNull|world.myAvatar", "getGameObjectS|serverIP",
        "getGameObject|world.myAvatar.dataLeaf.intState", "getGameObject|world.myAvatar.dataLeaf.intHP",
        "getGameObject|world.myAvatar.dataLeaf.intHPMax", "getGameObject|world.myAvatar.dataLeaf.intMP",
        "getGameObject|world.myAvatar.dataLeaf.intMPMax", "getGameObject|world.strMapName", "getGameObject|world.strFrame",
        "getGameObject|world.strPad", "getGameObject|world.myAvatar.dataLeaf.intLevel", "isNull|world.myAvatar.target",
        "getGameObject|world.myAvatar.objData.strClassName", "getGameObject|world.curRoom", "isNull|mcConnDetail.stage",
        "getTargetMonster|", "getGameObject|world.mapLoadInProgress",
    };
    private static readonly HashSet<string> Stable = new(StringComparer.Ordinal)
    {
        "getGameObject|world.myAvatar.items", "getGameObject|world.myAvatar.tempitems", "getGameObject|world.myAvatar.houseitems",
        "getGameObject|world.bankinfo.items", "getGameObject|world.questTree", "getGameObject|world.shopinfo",
        "getGameObject|world.myAvatar.objData.iUpgDays", "getGameObject|world.myAvatar.objData.iRank",
        "getGameObject|world.myAvatar.items.length", "getGameObjectS|loginInfo.strUsername",
    };
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        "killLag", "infiniteRange", "skipCutscenes", "rejectExcept", "modEnable", "modDisable", "disableDeathAd",
        "callGameFunction0|world.myAvatar.pMC.artLoaded", "callGameFunction|world.isQuestInProgress",
        "callGameFunction|world.getQuestValue", "callGameFunction|world.maximumQuestTurnIns",
        "callGameFunction|loaderInfo.applicationDomain.hasDefinition", "callGameFunction|loaderInfo.applicationDomain.getDefinition",
    };
    private static readonly Dictionary<string, string> RevOf = new(StringComparer.Ordinal)
    {
        ["getGameObject|world.myAvatar.items"] = "items", ["getGameObject|world.myAvatar.items.length"] = "items",
        ["getGameObject|world.myAvatar.tempitems"] = "temp", ["getGameObject|world.myAvatar.houseitems"] = "house",
        ["getGameObject|world.bankinfo.items"] = "bank", ["getGameObject|world.questTree"] = "quests", ["getGameObject|world.shopinfo"] = "shop",
    };
    // The WPF host is always headless. rejectExcept is deliberately NOT in LocalNoOp: it must reach the bridge so
    // the pending drop list is closed locally (wpf-bridge.js) instead of being answered with a silent no-op.
    private static readonly HashSet<string> LocalNoOp = new(StringComparer.Ordinal)
    {
        "infiniteRange", "skipCutscenes", "magnetize", "magnetise", "hidePlayers", "disableFX", "modEnable", "modDisable",
    };
    private static readonly HashSet<string> OnChange = new(StringComparer.Ordinal) { "killLag", "disableDeathAd" };
    private readonly ConcurrentDictionary<string, string> _lastSet = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (long At, long Pkt, long Gen, string? Value)> _stable = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (long At, string? Value)> _polled = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (long At, long Rev, string? Value)> _revCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Path, Type Type), (string Raw, IList List)> _parsed = new();
    private readonly ConcurrentDictionary<string, long> _lastErrorLog = new(StringComparer.Ordinal);
    private long _gen;

    public static int StableMaxMs = int.TryParse(Environment.GetEnvironmentVariable("SERAPH_STABLE_MS"), out int sm) ? sm : 2000;
    public static int PollTtlMs = int.TryParse(Environment.GetEnvironmentVariable("SERAPH_POLL_MS"), out int pt) ? pt : 100;
    public static int RevMaxMs = 60000;
    public static int ParseMemoMinChars = int.TryParse(Environment.GetEnvironmentVariable("SERAPH_PARSE_MEMO_CHARS"), out int pm) ? pm : 1024;
    public static int ErrorLogThrottleMs = 30000;
    public long StableHits, PollHits, PollMisses, RevHits, RevMisses, MirrorHits, LocalHits, ParseHits, ParseMisses;

    public object Stats() => new
    {
        mirrorHits = Interlocked.Read(ref MirrorHits), revHits = Interlocked.Read(ref RevHits), revMisses = Interlocked.Read(ref RevMisses),
        localHits = Interlocked.Read(ref LocalHits), pollHits = Interlocked.Read(ref PollHits), pollMisses = Interlocked.Read(ref PollMisses),
        stableHits = Interlocked.Read(ref StableHits), mirrorOn = _bridge.MirrorOn, revsOn = _bridge.RevsOn,
        parseHits = Interlocked.Read(ref ParseHits), parseMisses = Interlocked.Read(ref ParseMisses),
    };

    private static string? PlainKey(string function, object[] args) =>
        args.Length == 0 ? $"{function}|" : args.Length == 1 && args[0] is string a ? $"{function}|{a}" : null;

    private static string? PollKey(string function, object[] args)
    {
        string key = PlainKey(function, args) ?? "";
        return key.Length > 0 && Polled.Contains(key) ? key : null;
    }

    private static string? StableKey(string function, object[] args)
    {
        if (args.Length != 1 || args[0] is not string a)
            return null;
        string key = $"{function}|{a}";
        return Stable.Contains(key) || key.StartsWith("getGameObject|litePreference.data.", StringComparison.Ordinal) ? key : null;
    }

    private static bool IsRead(string f) =>
        f.StartsWith("get", StringComparison.OrdinalIgnoreCase) || f.StartsWith("is", StringComparison.OrdinalIgnoreCase)
        || f.StartsWith("can", StringComparison.OrdinalIgnoreCase) || f.StartsWith("has", StringComparison.OrdinalIgnoreCase)
        || f.StartsWith("available", StringComparison.Ordinal) || f.StartsWith("rebuild", StringComparison.Ordinal)
        || f.StartsWith("inventory", StringComparison.Ordinal);

    private static bool IsHarmless(string function, object[] args) =>
        Harmless.Contains(function) || (args.Length > 0 && args[0] is string a0 && Harmless.Contains($"{function}|{a0}"));

    private bool AnsweredHere(string function, object[] args, string? plain, out string? value)
    {
        value = null;
        if (LocalNoOp.Contains(function))
        {
            Interlocked.Increment(ref LocalHits);
            return true;
        }
        if (OnChange.Contains(function))
        {
            string v = string.Join(",", args.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)));
            if (_lastSet.TryGetValue(function, out string? last) && last == v)
            {
                Interlocked.Increment(ref LocalHits);
                return true;
            }
            _lastSet[function] = v;
            return false;
        }
        if (plain is not null && _bridge.MirrorOn && _bridge.Mirror.TryGetValue(plain, out value))
        {
            Interlocked.Increment(ref MirrorHits);
            return true;
        }
        return false;
    }

    public string? Call(string function, params object[] args) => Call<string>(function, args);

    public T? Call<T>(string function, params object[] args)
    {
        try
        {
            object? o = Call(function, typeof(T), args);
            return o is T t ? t : default;
        }
        catch
        {
            return default;
        }
    }

    public object? Call(string function, Type type, params object[] args)
    {
        // Before the bridge is up (or after it died) answer like a closed/not-logged-in client instead of letting
        // default interface helpers (IsWorldLoaded = !IsNull("world")) read a dead bridge as "world loaded".
        if (!_bridge.IsRunning)
        {
            if (function is "isNull" or "isNullS")
                return type == typeof(string) || type == typeof(object) ? "true" : true;
            if (function is "isLoggedIn" or "isKicked")
                return type == typeof(string) || type == typeof(object) ? "false" : false;
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }

        // Same cancellation point as Skua's FlashUtil: a stopped script dies at its next game call.
        if (_manager.Value.ShouldExit && Thread.CurrentThread.Name == "Script Thread")
            _manager.Value.ScriptCts?.Token.ThrowIfCancellationRequested();
        try
        {
            string? plain = PlainKey(function, args);
            string? s;
            string? revKey = plain is not null && _bridge.RevsOn && RevOf.TryGetValue(plain, out string? rk) ? rk : null;
            if (AnsweredHere(function, args, plain, out s))
            {
                // mirrored, or an option the model ignores
            }
            else if (revKey is not null)
            {
                long rev = _bridge.Revs.TryGetValue(revKey, out long r) ? r : -1;
                if (_revCache.TryGetValue(plain!, out var rc) && rc.Rev == rev && Environment.TickCount64 - rc.At < RevMaxMs)
                {
                    Interlocked.Increment(ref RevHits);
                    s = rc.Value;
                }
                else
                {
                    Interlocked.Increment(ref RevMisses);
                    long asked = Environment.TickCount64;
                    if (!Ask(function, args, out s, out bool answered))
                        return null;
                    if (answered && (_bridge.Revs.TryGetValue(revKey, out long r2) ? r2 : -1) == rev)
                        _revCache[plain!] = (asked, rev, s);
                }
            }
            else
            {
                string? key = PollKey(function, args);
                string? stableKey = key is null ? StableKey(function, args) : null;
                if (key is not null && _polled.TryGetValue(key, out var hit) && Environment.TickCount64 - hit.At < PollTtlMs)
                {
                    Interlocked.Increment(ref PollHits);
                    s = hit.Value;
                }
                else if (stableKey is not null && _stable.TryGetValue(stableKey, out var st) && st.Pkt == Interlocked.Read(ref _bridge.PacketGen)
                    && st.Gen == Interlocked.Read(ref _gen) && Environment.TickCount64 - st.At < StableMaxMs)
                {
                    Interlocked.Increment(ref StableHits);
                    s = st.Value;
                }
                else
                {
                    if (key is null && stableKey is null && !IsRead(function) && !IsHarmless(function, args))
                    {
                        Interlocked.Increment(ref _gen);
                        if (!_polled.IsEmpty)
                            _polled.Clear();
                        if (!_stable.IsEmpty)
                            _stable.Clear();
                    }
                    long asked = Environment.TickCount64;
                    long gen = Interlocked.Read(ref _gen);
                    long pkt = Interlocked.Read(ref _bridge.PacketGen);
                    if (!Ask(function, args, out s, out bool answered))
                        return null;
                    if (key is not null && answered)
                    {
                        Interlocked.Increment(ref PollMisses);
                        if (Interlocked.Read(ref _gen) == gen)
                            _polled[key] = (asked, s);
                    }
                    if (stableKey is not null && answered && Interlocked.Read(ref _gen) == gen && Interlocked.Read(ref _bridge.PacketGen) == pkt)
                        _stable[stableKey] = (asked, pkt, gen, s);
                }
            }
            if (s is null)
                return null;
            if (type == typeof(string) || type == typeof(object))
                return s;
            return Convert.ChangeType(s, Nullable.GetUnderlyingType(type) ?? type, CultureInfo.InvariantCulture);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            ReportError(function, args, e.Message);
            return null;
        }
    }

    // One round trip to the bridge. False when the bridge answered with an error (already reported); `answered` is
    // false on a timeout or a closed pipe, whose null must not be cached.
    private bool Ask(string function, object[] args, out string? s, out bool answered)
    {
        JObject body = new()
        {
            ["t"] = "c",
            ["f"] = function,
            ["a"] = WireArgs(args),
        };
        JToken? v = _bridge.Request(body);
        answered = v is not null;
        s = null;
        if (v is not null && v.Type == JTokenType.Object && v["error"] is JToken err)
        {
            ReportError(function, args, (string?)err ?? "unknown bridge error");
            return false;
        }
        s = v is null || v.Type == JTokenType.Null ? null : v.Type == JTokenType.String ? (string)v! : v.ToString(Formatting.None);
        return true;
    }

    private static JArray WireArgs(object[] args)
    {
        JArray arr = new();
        foreach (object? a in args)
        {
            if (a is null)
                arr.Add(JValue.CreateNull());
            else if (a is string or bool or int or long or double or float or short or byte or decimal)
                arr.Add(JToken.FromObject(a));
            else
                arr.Add(JToken.FromObject(a));
        }
        return arr;
    }

    // Password arguments never reach the log: login(user, pass) and callGameFunction("login", user, pass).
    private static object[] RedactArgs(string function, object[] args)
    {
        if (args.Length == 0)
            return args;
        if (string.Equals(function, "login", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
            return new[] { args[0]!, (object)"***" }.Concat(args.Skip(2)).ToArray();
        if ((function is "callGameFunction" or "callGameFunction0") && args.Length >= 3
            && args[0] is string gameFn && string.Equals(gameFn, "login", StringComparison.OrdinalIgnoreCase))
            return new[] { args[0]!, args[1]!, (object)"***" }.Concat(args.Skip(3)).ToArray();
        return args;
    }

    private void ReportError(string function, object[] args, string message)
    {
        object[] redacted = RedactArgs(function, args);
        string key = function + "|" + (redacted.Length > 0 ? Convert.ToString(redacted[0], CultureInfo.InvariantCulture) ?? "" : "");
        long now = Environment.TickCount64;
        if (_lastErrorLog.TryGetValue(key, out long last) && now - last < ErrorLogThrottleMs)
            return;
        _lastErrorLog[key] = now;
        string argText = redacted.Length == 0
            ? ""
            : $" args[{redacted.Length}] = {{{string.Join(", ", redacted.Select(a => a?.ToString() ?? "null"))}}}";
        _logger.FlashLog($"[bridge] {function}{argText}: {message}");
    }

    public object FromFlashXml(XElement el)
    {
        switch (el.Name.ToString())
        {
            case "number":
                return int.TryParse(el.Value, out int i) ? i : float.TryParse(el.Value, out float f) ? f : 0;
            case "true":
                return true;
            case "false":
                return false;
            case "null":
                return null!;
            case "array":
                return el.Elements().Select(e => FromFlashXml(e)).ToArray();
            case "object":
                IDictionary<string, object?> d = new ExpandoObject();
                foreach (XElement e in el.Elements())
                    d[e.Attribute("id")!.Value] = FromFlashXml(e.Elements().First());
                return d;
            default:
                return el.Value;
        }
    }

    public static string ToFlashXml(object? o)
    {
        switch (o)
        {
            case null:
                return "<null/>";
            case bool _:
                return $"<{o.ToString()!.ToLower()}/>";
            case double _:
            case float _:
            case long _:
            case int _:
                return $"<number>{o}</number>";
            case ExpandoObject _:
                System.Text.StringBuilder sb = new System.Text.StringBuilder().Append("<object>");
                foreach (KeyValuePair<string, object> kvp in (o as IDictionary<string, object>)!)
                    sb.Append($"<property id=\"{kvp.Key}\">{ToFlashXml(kvp.Value)}</property>");
                return sb.Append("</object>").ToString();
            default:
                if (o is Array)
                {
                    System.Text.StringBuilder _sb = new System.Text.StringBuilder().Append("<array>");
                    int k = 0;
                    foreach (object el in (object[])o)
                        _sb.Append($"<property id=\"{k++}\">{ToFlashXml(el)}</property>");
                    return _sb.Append("</array>").ToString();
                }
                return $"<string>{SecurityElement.Escape(o.ToString())}</string>";
        }
    }

    private static bool IsList(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>);

    private static T CopyList<T>(IList from)
    {
        var to = (IList)Activator.CreateInstance(typeof(T), from.Count)!;
        foreach (object? o in from)
            to.Add(o);
        return (T)to;
    }

    T? IFlashUtil.GetGameObject<T>(string path, T? def) where T : default
    {
        try
        {
            string? raw = ((IFlashUtil)this).GetGameObject(path);
            if (raw is null || ParseMemoMinChars <= 0 || raw.Length < ParseMemoMinChars || !IsList(typeof(T)))
                return JsonConvert.DeserializeObject<T>(raw!) ?? def;
            (string, Type) key = (path, typeof(T));
            if (_parsed.TryGetValue(key, out var hit) && (ReferenceEquals(hit.Raw, raw) || string.Equals(hit.Raw, raw, StringComparison.Ordinal)))
            {
                Interlocked.Increment(ref ParseHits);
                return CopyList<T>(hit.List);
            }
            Interlocked.Increment(ref ParseMisses);
            T? v = JsonConvert.DeserializeObject<T>(raw);
            if (v is not IList list)
                return v ?? def;
            _parsed[key] = (raw, list);
            return CopyList<T>(list);
        }
        catch
        {
            return def;
        }
    }

    public IFlashObject<T> CreateFlashObject<T>(string path) => new FlashObject<T>(Call<int>("lnkCreate", path), this);

    public void Dispose()
    {
        _bridge.FlashEvent -= OnBridgeFlashEvent;
        _bridge.ConnectionChanged -= OnBridgeConnectionChanged;
        _bridge.EngineEvent -= OnBridgeEngineEvent;
        _bridge.Dispose();
    }
}
