using Skua.Core.Interfaces;

namespace Skua.Core.Scripts;

public class ScriptHandlers : IScriptHandlers
{
    private List<IHandler> _currentHandlers = new();
    // Seraph patch 15: shared by the script thread and the handler timer; every use takes this lock, readers get a copy.
    private readonly object _sync = new();
    public IEnumerable<IHandler> CurrentHandlers { get { lock (_sync) return _currentHandlers.ToArray(); } }
    private volatile int _iHandler;

    public IHandler RegisterHandler(int ticks, Func<IScriptInterface, bool> function, string? name = null!)
    {
        string hName = name ?? _iHandler++.ToString();
        Handler handler = new(hName, ticks, function);
        lock (_sync)
            _currentHandlers.Add(handler);
        return handler;
    }

    public bool Remove(string name)
    {
        lock (_sync)
            return _currentHandlers.RemoveAll(h => h.Name == name) > 0;
    }

    public bool Remove(IHandler handler)
    {
        lock (_sync)
            return _currentHandlers.Remove(handler);
    }

    public bool Remove(List<IHandler> handlers)
    {
        lock (_sync)
            return _currentHandlers.RemoveAll(h => handlers.Contains(h)) == handlers.Count;
    }

    public void Clear()
    {
        lock (_sync)
            _currentHandlers.Clear();
    }
}