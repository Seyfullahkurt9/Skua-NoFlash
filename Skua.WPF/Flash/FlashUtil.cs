using Skua.Core.Flash;
using Skua.Core.Interfaces;
using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Security;
using System.Xml.Linq;

namespace Skua.WPF.Flash;

/// <summary>
/// Headless replacement for Skua's Shockwave Flash ActiveX wrapper.
///
/// The original implementation created an <c>AxShockwaveFlash</c> control, loaded <c>skua.swf</c> and answered
/// <c>&lt;invoke&gt;</c> XML calls through the Flash ActiveX bridge (plus CoreHook/EoLHook and CleanFlash checks).
/// None of that exists here: AQW runs through Seraph's Node.js socket client + skua.swf stand-in.
///
/// Milestone 1: this is a stub so the rest of Skua.WPF/Skua.Core can compile and run without Flash.
/// Milestone 2 replaces the body of <see cref="Call(string, Type, object[])"/> and friends with the line-JSON
/// IPC transport to <c>seraph/app/wpf-bridge.js</c> (ported from seraph/engine/host/IpcFlashUtil.cs).
/// </summary>
public class FlashUtil : IFlashUtil
{
    /// <summary>
    /// True once the Node bridge is connected (Milestone 2). Always false in the Milestone 1 stub.
    /// </summary>
    public bool IsConnected => false;

    public event FlashCallHandler? FlashCall;

    public void InitializeFlash()
    {
        // No Flash control to initialise. In Milestone 2 this starts the bridge handshake.
        _ = FlashCall;
    }

    public string? Call(string function, params object[] args)
    {
        return Call<string>(function, args);
    }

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
        // Milestone 1 stub: no game session exists, so answer as an empty/not-logged-in client.
        // isNull -> true keeps IFlashUtil.IsWorldLoaded false and every FlashObject<T> binding null-ish.
        if (function is "isNull" or "isNullS")
            return type == typeof(string) ? "true" : true;
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }

    /// <summary>
    /// Converts Flash XML values to .NET objects. Kept from the original FlashUtil (pure, no ActiveX dependency)
    /// because Skua.Core and script code call it directly.
    /// </summary>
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
                dynamic d = new ExpandoObject();
                el.Elements().ToList().ForEach(e => d[e.Attribute("id")!.Value] = FromFlashXml(e.Elements().First()));
                return d;

            default:
                return el.Value;
        }
    }

    /// <summary>
    /// Converts .NET values to the XML shape skua.swf used to receive (kept for scripts/tests that rely on it).
    /// </summary>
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
                    foreach (object el in (o as Array)!)
                        _sb.Append($"<property id=\"{k++}\">{ToFlashXml(el)}</property>");
                    return _sb.Append("</array>").ToString();
                }
                return $"<string>{SecurityElement.Escape(o.ToString())}</string>";
        }
    }

    public IFlashObject<T> CreateFlashObject<T>(string path)
    {
        // Milestone 1 stub: no live FlashObject store; id 0 answers from Call() defaults.
        return new FlashObject<T>(0, this);
    }

    public void Dispose()
    {
        // Nothing unmanaged to release without ActiveX. Milestone 2 closes the bridge connection here.
    }
}
