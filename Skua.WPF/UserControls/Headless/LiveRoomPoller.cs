using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Players;
using Skua.Core.Models.Quests;
using Skua.Core.Models.Skills;
using Skua.WPF.Flash;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.WPF.UserControls.Headless;

/// <summary>
/// Polls Skua.Core / the bridge world model on a background thread (~200 ms) and hands immutable snapshots to the
/// UI. Never touches WPF objects; the view marshals every update with Dispatcher.InvokeAsync.
/// </summary>
public sealed class LiveRoomPoller : IDisposable
{
    private readonly IScriptInterface _bot;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private int _ticks;

    public event Action<LiveRoomSnapshot>? SnapshotReady;

    public LiveRoomPoller(IScriptInterface bot)
    {
        _bot = bot;
    }

    public void Start()
    {
        if (_loop is { IsCompleted: false })
            return;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts.Cancel(); } catch { /* already disposed */ }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            LiveRoomSnapshot snap;
            try
            {
                snap = Build(++_ticks);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception e)
            {
                snap = new LiveRoomSnapshot { Connected = false, ConnectionText = $"poll error: {e.Message}" };
            }
            try { SnapshotReady?.Invoke(snap); } catch { /* UI listener failed; keep polling */ }
            try
            {
                await Task.Delay(200, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private LiveRoomSnapshot Build(int tick)
    {
        LiveRoomSnapshot snap = new();
        FlashUtil? flash = _bot.Flash as FlashUtil;
        bool bridgeUp = flash is { IsConnected: true };
        bool loggedIn = Safe(() => _bot.Player.LoggedIn, false);
        bool playing = Safe(() => _bot.Player.Playing, false);
        snap.Connected = bridgeUp && (loggedIn || playing);
        snap.ConnectionText = !bridgeUp ? "Bridge offline" : playing ? "In game" : loggedIn ? "Logged in" : "Disconnected";

        BridgeSnapshot? bs = null;
        try { bs = flash?.GetBridgeSnapshot(); } catch { /* optional */ }

        snap.Username = Safe(() => _bot.Player.Username ?? string.Empty, string.Empty);
        if (string.IsNullOrEmpty(snap.Username)) snap.Username = bs?.Username ?? string.Empty;
        snap.Server = !string.IsNullOrWhiteSpace(bs?.ServerName) ? bs!.ServerName : Safe(() => _bot.Player.ServerIP ?? string.Empty, string.Empty);
        snap.Map = Safe(() => _bot.Map.Name ?? string.Empty, string.Empty);
        snap.RoomID = Safe(() => _bot.Map.RoomID, 0);
        snap.Cell = Safe(() => _bot.Player.Cell ?? string.Empty, string.Empty);
        snap.Pad = Safe(() => _bot.Player.Pad ?? string.Empty, string.Empty);
        snap.ClassName = Safe(() => _bot.Player.CurrentClass?.Name ?? string.Empty, string.Empty);
        snap.ClassRank = Safe(() => _bot.Player.CurrentClassRank, 0);
        snap.Level = Safe(() => _bot.Player.Level, 0);
        snap.HP = Safe(() => _bot.Player.Health, 0);
        snap.MaxHP = Safe(() => _bot.Player.MaxHealth, 0);
        snap.MP = Safe(() => _bot.Player.Mana, 0);
        snap.MaxMP = Safe(() => _bot.Player.MaxMana, 0);
        snap.Gold = Safe(() => _bot.Player.Gold, 0);
        snap.AC = Safe(() => _bot.Player.Coins, 0);
        snap.ScriptRunning = Safe(() => _bot.Manager.ScriptRunning, false);
        snap.ScriptName = Safe(() => Path.GetFileName(_bot.Manager.LoadedScript ?? string.Empty), string.Empty);
        snap.BankLoaded = Safe(() => _bot.Bank.Loaded, false);

        // Class skill bar (world.actions.active, slots 0-4). Remaining cooldown is derived from the game's own
        // last-use timestamp + base cooldown; haste and the global cooldown are not applied here.
        SkillInfo[]? skills = Safe<SkillInfo[]?>(() => _bot.Player.Skills, null);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int slot = 0; slot < 5; slot++)
        {
            SkillInfo? skill = skills is not null && slot < skills.Length ? skills[slot] : null;
            if (skill is null)
            {
                snap.Skills.Add(SkillSlotInfo.Empty(slot + 1));
                continue;
            }

            int remaining = 0;
            if (skill.Cooldown > 0 && skill.LastUse > 0)
            {
                long end = skill.LastUse + skill.Cooldown;
                remaining = (int)Math.Clamp(end - nowMs, 0, skill.Cooldown);
            }
            snap.Skills.Add(new SkillSlotInfo(
                slot + 1,
                true,
                (skill.Name ?? string.Empty).Trim(),
                (skill.Icon ?? string.Empty).Trim(),
                Math.Max(0, skill.Cooldown),
                remaining,
                Math.Max(0, skill.MP),
                skill.IsOk,
                skill.Locked,
                skill.Auto,
                (skill.Description ?? string.Empty).Trim()));
        }

        // Monsters: current cell first, alive first, then by map id.
        Monster? target = Safe<Monster?>(() => _bot.Player.Target, null);
        List<Monster> monsters = Safe(() => _bot.Monsters.MapMonsters ?? new List<Monster>(), new List<Monster>());
        foreach (Monster m in monsters.Where(m => m is not null)
            .OrderByDescending(m => string.Equals(m.Cell, snap.Cell, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => m.Alive)
            .ThenBy(m => m.MapID != 0 ? m.MapID : m.ID))
        {
            bool isTarget = target is not null && ((m.MapID != 0 && m.MapID == target.MapID) || (m.ID != 0 && m.ID == target.ID));
            snap.Monsters.Add(new MonsterInfo(
                m.MapID, m.ID, (m.Name ?? string.Empty).Trim(), m.Cell ?? string.Empty,
                m.HP, m.MaxHP, m.Alive, isTarget,
                string.Equals(m.Cell, snap.Cell, StringComparison.OrdinalIgnoreCase)));
        }

        // Players in the room; party highlight and class names come from the bridge's world model.
        HashSet<string> party = new(bs?.PartyMembers ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        List<PlayerInfo> players = Safe(() => _bot.Map.Players ?? new List<PlayerInfo>(), new List<PlayerInfo>());
        foreach (PlayerInfo p in players.Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
            .OrderByDescending(p => string.Equals((p.Name ?? string.Empty).Trim(), snap.Username, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => string.Equals(p.Cell, snap.Cell, StringComparison.OrdinalIgnoreCase))
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            string name = (p.Name ?? string.Empty).Trim();
            string cls = string.Empty;
            if (bs?.Classes is not null && bs.Classes.TryGetValue(name.ToLowerInvariant(), out string? c))
                cls = c ?? string.Empty;
            if (string.IsNullOrEmpty(cls) && string.Equals(name, snap.Username, StringComparison.OrdinalIgnoreCase))
                cls = snap.ClassName;
            snap.Players.Add(new PlayerRowInfo(
                name, p.Level, p.HP, p.MaxHP, p.Cell ?? string.Empty, p.Pad ?? string.Empty, p.AFK,
                party.Contains(name), string.Equals(name, snap.Username, StringComparison.OrdinalIgnoreCase), cls));
        }

        // Active quests: progress from the game's own slot value / turn-in counter.
        List<Quest> active = Safe(() => _bot.Quests.Active ?? new List<Quest>(), new List<Quest>());
        foreach (Quest q in active.Where(q => q is not null))
        {
            int slotValue = Safe(() => _bot.Flash.CallGameFunction<int>("world.getQuestValue", q.Slot), -1);
            int maxTurnIns = Safe(() => _bot.Flash.CallGameFunction<int>("world.maximumQuestTurnIns", q.ID), -1);
            string req = string.Empty;
            try { req = string.Join(", ", q.Requirements.Select(r => $"{r.Name?.Trim()} x{r.Quantity}")); }
            catch { /* requirement list is optional */ }
            string progress = maxTurnIns >= 0 ? $"slot {q.Slot}: {slotValue} · turn-ins {maxTurnIns}" : $"slot {q.Slot}: {slotValue}";
            bool canComplete = Safe(() => _bot.Quests.CanComplete(q.ID), string.Equals(q.Status, "c", StringComparison.OrdinalIgnoreCase));
            snap.Quests.Add(new QuestRowInfo(q.ID, (q.Name ?? string.Empty).Trim(), progress, req, canComplete));
        }

        // Pending drops (Skua's ScriptDrop list; kept in sync with the bridge's local reject list).
        List<ItemBase> drops = Safe(() => _bot.Drops.CurrentDropInfos.ToList(), new List<ItemBase>());
        foreach (ItemBase d in drops.Where(d => d is not null))
            snap.Drops.Add(new DropRowInfo(d.ID, (d.Name ?? string.Empty).Trim(), d.Quantity, d.Coins, d.Temp));

        // Inventory / bank lists are rev-cached in FlashUtil; only rebuilt when their structure moves.
        if (tick % 2 == 1)
        {
            List<InventoryItem> inv = Safe(() => _bot.Inventory.Items?.ToList() ?? new List<InventoryItem>(), new List<InventoryItem>());
            foreach (InventoryItem it in inv.Where(i => i is not null))
                snap.Inventory.Add(ItemInfo(it));
            List<InventoryItem> bank = Safe(() => _bot.Bank.Items?.ToList() ?? new List<InventoryItem>(), new List<InventoryItem>());
            foreach (InventoryItem it in bank.Where(i => i is not null))
                snap.Bank.Add(ItemInfo(it));
        }
        else
        {
            snap.Inventory.AddRange(_lastInventory);
            snap.Bank.AddRange(_lastBank);
        }
        _lastInventory = snap.Inventory;
        _lastBank = snap.Bank;

        return snap;
    }

    private List<ItemRowInfo> _lastInventory = new();
    private List<ItemRowInfo> _lastBank = new();

    private static ItemRowInfo ItemInfo(InventoryItem it) => new(
        it.ID, it.CharItemID, (it.Name ?? string.Empty).Trim(), it.Quantity,
        it.Category.ToString(), it.Equipped, it.Level, it.EnhancementLevel, it);

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch { return fallback; }
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
    }
}
