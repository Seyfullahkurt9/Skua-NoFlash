using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Skua.WPF.UserControls.Headless;

public partial class LiveRoomView : UserControl
{
    private enum HudDrawer { None, Inventory, Bank, Quests }

    private static readonly string[] ItemTypes = { "All types", "Weapon", "Armor", "Class", "Pet", "Enhancement", "House", "Item", "Other" };

    private readonly IScriptInterface? _bot;
    private readonly ILogService? _logger;
    private LiveRoomPoller? _poller;

    private readonly ObservableCollection<MonsterCard> _monsters = new();
    private readonly ObservableCollection<PlayerRow> _players = new();
    private readonly ObservableCollection<QuestRow> _quests = new();
    private readonly ObservableCollection<DropRow> _drops = new();
    private readonly ObservableCollection<ItemRow> _inventoryView = new();
    private readonly ObservableCollection<ItemRow> _bankView = new();
    private readonly ObservableCollection<SkillSlot> _skillSlots = new();
    private readonly ListCollectionView _currentMonsterView;
    private readonly ListCollectionView _otherMonsterView;

    private List<ItemRowInfo> _snapInventory = new();
    private List<ItemRowInfo> _snapBank = new();
    private List<QuestRowInfo> _snapQuests = new();
    private bool _bankLoaded;
    private bool _ready;
    private bool _compact;
    private bool _dockStack;
    private HudDrawer _drawer = HudDrawer.None;

    /// <summary>Raised when the bottom dock's Party / Hub button is clicked.</summary>
    public event Action? HubRequested;

    public LiveRoomView()
    {
        InitializeComponent();
        _bot = Ioc.Default.GetService<IScriptInterface>();
        _logger = Ioc.Default.GetService<ILogService>();

        _currentMonsterView = new ListCollectionView(_monsters)
        {
            Filter = o => o is MonsterCard m && m.InCurrentCell,
            IsLiveFiltering = true,
        };
        _currentMonsterView.LiveFilteringProperties.Add(nameof(MonsterCard.InCurrentCell));

        _otherMonsterView = new ListCollectionView(_monsters)
        {
            Filter = o => o is MonsterCard m && !m.InCurrentCell,
            IsLiveFiltering = true,
            IsLiveGrouping = true,
        };
        _otherMonsterView.LiveFilteringProperties.Add(nameof(MonsterCard.InCurrentCell));
        _otherMonsterView.LiveGroupingProperties.Add(nameof(MonsterCard.Cell));
        _otherMonsterView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MonsterCard.Cell)));

        MonsterList.ItemsSource = _currentMonsterView;
        OtherMonsterList.ItemsSource = _otherMonsterView;
        PlayerList.ItemsSource = _players;
        QuestList.ItemsSource = _quests;
        DropList.ItemsSource = _drops;
        InventoryList.ItemsSource = _inventoryView;
        BankList.ItemsSource = _bankView;
        for (int slot = 1; slot <= 5; slot++)
            _skillSlots.Add(new SkillSlot(slot));
        SkillList.ItemsSource = _skillSlots;

        InventoryTypeBox.ItemsSource = ItemTypes;
        BankTypeBox.ItemsSource = ItemTypes;
        InventoryTypeBox.SelectedIndex = 0;
        BankTypeBox.SelectedIndex = 0;

        _ready = true;
        SetDrawer(HudDrawer.None);
        UpdateCompactMode();
    }

    public void Start()
    {
        if (_bot is null)
            return;
        if (_poller is not null)
        {
            _poller.SnapshotReady -= OnSnapshot;
            _poller.Stop();
            _poller.Dispose();
        }
        _poller = new LiveRoomPoller(_bot);
        _poller.SnapshotReady += OnSnapshot;
        _poller.Start();
    }

    public void Stop()
    {
        if (_poller is null)
            return;
        _poller.SnapshotReady -= OnSnapshot;
        _poller.Stop();
    }

    private void OnSnapshot(LiveRoomSnapshot snap)
    {
        // Called on the poller thread; every UI write happens on the dispatcher.
        _ = Dispatcher.InvokeAsync(() => Apply(snap), DispatcherPriority.Background);
    }

    private Brush ResBrush(string key) => (Brush)FindResource(key);

    private void Apply(LiveRoomSnapshot snap)
    {
        // ---- top-left player unit frame ----
        UsernameText.Text = string.IsNullOrWhiteSpace(snap.Username) ? "—" : snap.Username;
        ConnText.Text = string.IsNullOrWhiteSpace(snap.ConnectionText) ? "Disconnected" : snap.ConnectionText;
        StatusDot.Fill = snap.Connected
            ? ResBrush("HudGoodBrush")
            : snap.ConnectionText.Contains("offline", StringComparison.OrdinalIgnoreCase) || snap.ConnectionText.Contains("error", StringComparison.OrdinalIgnoreCase)
                ? ResBrush("HudDangerBrush")
                : ResBrush("HudAccentBrush");
        ServerText.Text = string.IsNullOrWhiteSpace(snap.Server) ? string.Empty : $"· {snap.Server}";
        ClassText.Text = string.IsNullOrWhiteSpace(snap.ClassName)
            ? "No class"
            : $"{snap.ClassName}{(snap.ClassRank > 0 ? $" · R{snap.ClassRank}" : "")}";
        LevelText.Text = snap.Level.ToString();
        HpBar.Value = snap.MaxHP > 0 ? Math.Clamp(snap.HP * 100.0 / snap.MaxHP, 0, 100) : 0;
        HpText.Text = string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0}", snap.HP, snap.MaxHP);
        MpBar.Value = snap.MaxMP > 0 ? Math.Clamp(snap.MP * 100.0 / snap.MaxMP, 0, 100) : 0;
        MpText.Text = string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0}", snap.MP, snap.MaxMP);
        GoldText.Text = string.Format(CultureInfo.InvariantCulture, "{0:N0} G", snap.Gold);
        AcText.Text = string.Format(CultureInfo.InvariantCulture, "{0:N0} AC", snap.AC);

        // ---- top-right map / script cluster ----
        MapText.Text = string.IsNullOrWhiteSpace(snap.Map)
            ? "—"
            : $"{snap.Map}{(snap.RoomID != 0 ? $" #{snap.RoomID}" : "")}";
        CellText.Text = $"{(string.IsNullOrWhiteSpace(snap.Cell) ? "—" : snap.Cell)} / {(string.IsNullOrWhiteSpace(snap.Pad) ? "—" : snap.Pad)}";
        ScriptText.Text = snap.ScriptRunning
            ? (string.IsNullOrWhiteSpace(snap.ScriptName) ? "Running" : $"Running · {snap.ScriptName}")
            : (string.IsNullOrWhiteSpace(snap.ScriptName) ? "Idle" : $"Idle · {snap.ScriptName}");
        ScriptDot.Fill = snap.ScriptRunning ? ResBrush("HudGoodBrush") : ResBrush("HudDimBrush");
        ScriptText.Foreground = snap.ScriptRunning ? ResBrush("HudTextBrush") : ResBrush("HudMutedBrush");

        // ---- target (derived from the monster list; no extra bridge call) ----
        MonsterInfo? target = snap.Monsters.FirstOrDefault(m => m.IsTarget);
        if (target is null)
        {
            TargetFrame.Visibility = Visibility.Collapsed;
        }
        else
        {
            double pct = target.MaxHP > 0 ? Math.Clamp(target.HP * 100.0 / target.MaxHP, 0, 100) : 0;
            TargetFrame.Visibility = Visibility.Visible;
            TargetFrame.BorderBrush = target.Alive ? ResBrush("HudAccentBrush") : ResBrush("HudDimBrush");
            TargetNameText.Text = string.IsNullOrWhiteSpace(target.Name) ? "(unnamed monster)" : target.Name;
            TargetStateText.Text = target.Alive ? "TARGET" : "DEAD";
            TargetStateText.Foreground = target.Alive ? ResBrush("HudAccentBrush") : ResBrush("HudDimBrush");
            TargetHpBar.Value = pct;
            TargetHpText.Text = string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0}", target.HP, target.MaxHP);
            TargetPercentText.Text = pct.ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        // ---- room: monsters, players, quests, drops ----
        Sync(_monsters, snap.Monsters, i => $"{i.MapID}:{i.ID}", m => $"{m.MapID}:{m.ID}", i => new MonsterCard(i), (m, i) => m.Update(i));
        int currentCount = snap.Monsters.Count(m => m.InCurrentCell);
        int otherCount = snap.Monsters.Count - currentCount;
        CurrentCountText.Text = $"{currentCount} monster{(currentCount == 1 ? "" : "s")}";
        OtherCountText.Text = $"{otherCount} monster{(otherCount == 1 ? "" : "s")}";
        CurrentEmpty.Visibility = currentCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        OtherEmpty.Visibility = otherCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        OtherMonsterList.Visibility = otherCount == 0 ? Visibility.Collapsed : Visibility.Visible;

        Sync(_players, snap.Players, i => i.Name.ToLowerInvariant(), p => p.Name.ToLowerInvariant(), i => new PlayerRow(i), (p, i) => p.Update(i));
        PlayerCountText.Text = _players.Count.ToString();
        PlayersEmpty.Visibility = _players.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayerList.Visibility = _players.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        Sync(_drops, snap.Drops, i => i.ID.ToString(), d => d.ID.ToString(), i => new DropRow(i), (d, i) => d.Update(i));
        DropCountText.Text = _drops.Count.ToString();
        UpdateDropVisibility();

        // ---- drawers: quests, inventory, bank ----
        _snapQuests = snap.Quests;
        RefreshQuestView();
        _snapInventory = snap.Inventory;
        _snapBank = snap.Bank;
        _bankLoaded = snap.BankLoaded;
        RefreshInventoryView();
        RefreshBankView();
        BankStatusText.Text = snap.BankLoaded ? $"loaded · {_snapBank.Count} items" : "not loaded";

        // ---- skill bar ----
        for (int i = 0; i < _skillSlots.Count; i++)
        {
            SkillSlotInfo info = i < snap.Skills.Count ? snap.Skills[i] : SkillSlotInfo.Empty(i + 1);
            _skillSlots[i].Update(info);
        }
        bool anySkills = snap.Skills.Any(s => s.Present);
        SkillList.Visibility = anySkills ? Visibility.Visible : Visibility.Collapsed;
        SkillFallback.Visibility = anySkills ? Visibility.Collapsed : Visibility.Visible;
        SkillFallback.Text = snap.ScriptRunning && !string.IsNullOrWhiteSpace(snap.ScriptName)
            ? $"No skills loaded · {snap.ScriptName} running"
            : "No skills loaded";
    }

    private static void Sync<TModel, TInfo>(ObservableCollection<TModel> target, IReadOnlyList<TInfo> source,
        Func<TInfo, string> infoKey, Func<TModel, string> modelKey, Func<TInfo, TModel> create, Action<TModel, TInfo> update)
        where TModel : class
    {
        bool same = target.Count == source.Count;
        if (same)
        {
            for (int i = 0; i < source.Count; i++)
            {
                if (!string.Equals(modelKey(target[i]), infoKey(source[i]), StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }
        if (!same)
        {
            target.Clear();
            foreach (TInfo info in source)
                target.Add(create(info));
            return;
        }
        for (int i = 0; i < source.Count; i++)
            update(target[i], source[i]);
    }

    // ---- Inventory / Bank / Quests filtering ----
    private static bool MatchesQuery(string name, int id, string query)
    {
        if (string.IsNullOrEmpty(query))
            return true;
        return (name ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase)
            || id.ToString().Contains(query, StringComparison.Ordinal);
    }

    private static string SelectedType(ComboBox box) => box.SelectedItem as string ?? "All types";

    private static bool MatchesItem(ItemRowInfo i, string query, bool equippedOnly, bool acOnly, bool memberOnly, string type)
    {
        if (equippedOnly && !i.Equipped)
            return false;
        if (acOnly && !(i.Item?.Coins ?? false))
            return false;
        if (memberOnly && !(i.Item?.Upgrade ?? false))
            return false;
        if (!string.Equals(type, "All types", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ItemIconMap.FilterGroup(i.Item), type, StringComparison.OrdinalIgnoreCase))
            return false;
        return MatchesQuery(i.Name, i.ID, query);
    }

    private void RefreshInventoryView()
    {
        string query = InventorySearchBox.Text?.Trim() ?? string.Empty;
        bool equipped = InventoryEquippedFilter.IsChecked == true;
        bool ac = InventoryAcFilter.IsChecked == true;
        bool member = InventoryMemberFilter.IsChecked == true;
        string type = SelectedType(InventoryTypeBox);
        List<ItemRowInfo> list = _snapInventory.Where(i => MatchesItem(i, query, equipped, ac, member, type)).ToList();
        Sync(_inventoryView, list, i => $"{i.ID}:{i.CharItemID}", r => $"{r.ID}:{r.CharItemID}", i => new ItemRow(i), (r, i) => r.Update(i));
        InventoryEmptyText.Visibility = _inventoryView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InventoryEmptyText.Text = _snapInventory.Count == 0
            ? "Inventory is empty."
            : "No inventory items match your search and filters.";
        UpdateDrawerHeader();
    }

    private void RefreshBankView()
    {
        string query = BankSearchBox.Text?.Trim() ?? string.Empty;
        bool ac = BankAcFilter.IsChecked == true;
        bool member = BankMemberFilter.IsChecked == true;
        string type = SelectedType(BankTypeBox);
        List<ItemRowInfo> list = _snapBank.Where(i => MatchesItem(i, query, false, ac, member, type)).ToList();
        Sync(_bankView, list, i => $"{i.ID}:{i.CharItemID}", r => $"{r.ID}:{r.CharItemID}", i => new ItemRow(i), (r, i) => r.Update(i));
        BankEmptyText.Visibility = _bankView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BankEmptyText.Text = !_bankLoaded
            ? "Bank is not loaded. Click Load Bank to fetch it."
            : _snapBank.Count == 0
                ? "Bank is empty."
                : "No bank items match your search and filters.";
        UpdateDrawerHeader();
    }

    private void RefreshQuestView()
    {
        string query = QuestSearchBox.Text?.Trim() ?? string.Empty;
        bool readyOnly = QuestReadyFilter.IsChecked == true;
        List<QuestRowInfo> list = _snapQuests
            .Where(q => (!readyOnly || q.CanComplete) && MatchesQuery(q.Name, q.ID, query))
            .ToList();
        Sync(_quests, list, i => i.ID.ToString(), q => q.ID.ToString(), i => new QuestRow(i), (q, i) => q.Update(i));
        QuestEmptyText.Visibility = _quests.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QuestEmptyText.Text = _snapQuests.Count == 0
            ? "No active quests."
            : "No active quests match your search and filters.";
        UpdateDrawerHeader();
    }

    private void InventorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => Guarded(RefreshInventoryView);
    private void BankSearchBox_TextChanged(object sender, TextChangedEventArgs e) => Guarded(RefreshBankView);
    private void QuestSearchBox_TextChanged(object sender, TextChangedEventArgs e) => Guarded(RefreshQuestView);
    private void InventoryFilter_Changed(object sender, RoutedEventArgs e) => Guarded(RefreshInventoryView);
    private void BankFilter_Changed(object sender, RoutedEventArgs e) => Guarded(RefreshBankView);
    private void QuestFilter_Changed(object sender, RoutedEventArgs e) => Guarded(RefreshQuestView);
    private void InventoryTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => Guarded(RefreshInventoryView);
    private void BankTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => Guarded(RefreshBankView);

    private void Guarded(Action action)
    {
        if (_ready)
            action();
    }

    private void InventoryReset_Click(object sender, RoutedEventArgs e)
    {
        _ready = false;
        InventorySearchBox.Text = string.Empty;
        InventoryEquippedFilter.IsChecked = false;
        InventoryAcFilter.IsChecked = false;
        InventoryMemberFilter.IsChecked = false;
        InventoryTypeBox.SelectedIndex = 0;
        _ready = true;
        RefreshInventoryView();
    }

    private void BankReset_Click(object sender, RoutedEventArgs e)
    {
        _ready = false;
        BankSearchBox.Text = string.Empty;
        BankAcFilter.IsChecked = false;
        BankMemberFilter.IsChecked = false;
        BankTypeBox.SelectedIndex = 0;
        _ready = true;
        RefreshBankView();
    }

    private void QuestReset_Click(object sender, RoutedEventArgs e)
    {
        _ready = false;
        QuestSearchBox.Text = string.Empty;
        QuestReadyFilter.IsChecked = false;
        _ready = true;
        RefreshQuestView();
    }

    // ---- Drawer / bottom navigation ----
    private void SetDrawer(HudDrawer drawer)
    {
        _drawer = drawer;
        InventoryDrawer.Visibility = drawer == HudDrawer.Inventory ? Visibility.Visible : Visibility.Collapsed;
        BankDrawer.Visibility = drawer == HudDrawer.Bank ? Visibility.Visible : Visibility.Collapsed;
        QuestsDrawer.Visibility = drawer == HudDrawer.Quests ? Visibility.Visible : Visibility.Collapsed;
        DrawerHost.Visibility = drawer == HudDrawer.None ? Visibility.Collapsed : Visibility.Visible;

        RoomButton.IsChecked = drawer == HudDrawer.None;
        InventoryButton.IsChecked = drawer == HudDrawer.Inventory;
        BankButton.IsChecked = drawer == HudDrawer.Bank;
        QuestsButton.IsChecked = drawer == HudDrawer.Quests;
        HubButton.IsChecked = false;
        UpdateDropVisibility();

        if (drawer == HudDrawer.None)
            return;

        (string title, string iconKey) = drawer switch
        {
            HudDrawer.Inventory => ("Inventory", "IconBag"),
            HudDrawer.Bank => ("Bank", "IconBank"),
            HudDrawer.Quests => ("Quests", "IconQuests"),
            _ => ("", "IconBag"),
        };
        DrawerTitleText.Text = title;
        DrawerIcon.Data = (Geometry)FindResource(iconKey);
        UpdateDrawerHeader();

        if (drawer == HudDrawer.Inventory)
            InventorySearchBox.Focus();
        else if (drawer == HudDrawer.Bank)
            BankSearchBox.Focus();
        else if (drawer == HudDrawer.Quests)
            QuestSearchBox.Focus();
    }

    private void UpdateDropVisibility()
    {
        bool hasDrops = _drops.Count > 0;
        DropToastHost.Visibility = hasDrops && _drawer == HudDrawer.None ? Visibility.Visible : Visibility.Collapsed;
        DrawerDropsButton.Visibility = hasDrops && _drawer != HudDrawer.None ? Visibility.Visible : Visibility.Collapsed;
        DrawerDropsButton.Content = hasDrops ? $"View pending drops ({_drops.Count})" : "View pending drops";
    }

    private void UpdateDrawerHeader()
    {
        switch (_drawer)
        {
            case HudDrawer.Inventory:
                DrawerCountText.Text = $"{_inventoryView.Count} of {_snapInventory.Count} items";
                break;
            case HudDrawer.Bank:
                DrawerCountText.Text = $"{_bankView.Count} of {_snapBank.Count} items";
                break;
            case HudDrawer.Quests:
                DrawerCountText.Text = $"{_quests.Count} of {_snapQuests.Count} quests";
                break;
        }
    }

    private void RoomButton_Click(object sender, RoutedEventArgs e) => SetDrawer(HudDrawer.None);

    private void InventoryButton_Click(object sender, RoutedEventArgs e)
        => SetDrawer(_drawer == HudDrawer.Inventory ? HudDrawer.None : HudDrawer.Inventory);

    private void BankButton_Click(object sender, RoutedEventArgs e)
        => SetDrawer(_drawer == HudDrawer.Bank ? HudDrawer.None : HudDrawer.Bank);

    private void QuestsButton_Click(object sender, RoutedEventArgs e)
        => SetDrawer(_drawer == HudDrawer.Quests ? HudDrawer.None : HudDrawer.Quests);

    private void HubButton_Click(object sender, RoutedEventArgs e)
    {
        HubButton.IsChecked = false;
        SetDrawer(HudDrawer.None);
        HubRequested?.Invoke();
    }

    private void DrawerClose_Click(object sender, RoutedEventArgs e) => SetDrawer(HudDrawer.None);

    private void DrawerDropsButton_Click(object sender, RoutedEventArgs e) => SetDrawer(HudDrawer.None);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (NavPopup.IsOpen)
            {
                NavPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (_drawer != HudDrawer.None)
            {
                SetDrawer(HudDrawer.None);
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    // ---- Responsive layout ----
    private void LiveRoomView_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCompactMode();

    private void UpdateCompactMode()
    {
        double width = ActualWidth;
        if (width <= 0)
            return;

        bool compact = width < 820;
        bool dockStack = width < 760;
        if (compact == _compact && dockStack == _dockStack)
            return;
        _compact = compact;
        _dockStack = dockStack;

        PlayerFrame.Width = compact ? 316 : 356;
        MapCluster.Width = compact ? 212 : 252;
        SidebarColumn.Width = new GridLength(compact ? 204 : 240);
        Resources["MonsterTileWidth"] = compact ? 172.0 : 196.0;
        Resources["OtherRowWidth"] = compact ? 188.0 : 212.0;

        TopHudExtraRow.Height = compact ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(TargetFrame, compact ? 1 : 0);
        Grid.SetColumn(TargetFrame, compact ? 0 : 1);
        Grid.SetColumnSpan(TargetFrame, compact ? 3 : 1);
        TargetFrame.Margin = compact ? new Thickness(0, 7, 0, 0) : new Thickness(14, 0, 14, 0);

        DockExtraRow.Height = dockStack ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(SkillBarPanel, 0);
        Grid.SetColumn(SkillBarPanel, 0);
        Grid.SetColumnSpan(SkillBarPanel, dockStack ? 2 : 1);
        SkillBarPanel.Margin = dockStack ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 12, 0);
        Grid.SetRow(NavBar, dockStack ? 1 : 0);
        Grid.SetColumn(NavBar, dockStack ? 0 : 1);
        Grid.SetColumnSpan(NavBar, dockStack ? 2 : 1);
    }

    // ---- Join / Jump popup ----
    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        NavPopup.IsOpen = NavButton.IsChecked == true;
    }

    private void NavPopup_Closed(object sender, EventArgs e)
    {
        NavButton.IsChecked = false;
    }

    // ---- Actions (bridge semantics preserved) ----
    private void Log(string message) => _logger?.FlashLog($"[LiveRoom] {message}");

    private void Run(string what, Action action)
    {
        _ = Task.Run(() =>
        {
            try { action(); }
            catch (Exception ex) { Log($"{what} failed: {ex.Message}"); }
        });
    }

    private void MonsterCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_bot is null || (sender as FrameworkElement)?.DataContext is not MonsterCard card)
            return;
        if (!card.Alive)
            return;
        Run($"attack {card.Name}", () =>
        {
            if (card.InCurrentCell)
            {
                // attackMonsterID only targets monsters in the current cell; pass MonMapID (fall back to MonID).
                if (!_bot.Combat.Attack(card.MapID != 0 ? card.MapID : card.ID))
                    Log($"could not target {card.Name} (gone or blocked)");
            }
            else
            {
                _bot.Map.Jump(card.Cell, "Left");
            }
        });
    }

    private void JoinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null)
            return;
        string map = JoinMapBox.Text?.Trim() ?? string.Empty;
        if (map.Length == 0)
        {
            NavStatusText.Text = "enter a map name";
            return;
        }
        string cell = string.IsNullOrWhiteSpace(JoinCellBox.Text) ? "Enter" : JoinCellBox.Text.Trim();
        string pad = string.IsNullOrWhiteSpace(JoinPadBox.Text) ? "Spawn" : JoinPadBox.Text.Trim();
        JoinButton.IsEnabled = false;
        NavStatusText.Text = $"joining {map}...";
        _ = Task.Run(() =>
        {
            try
            {
                _bot.Map.Join(map, cell, pad);
                _ = Dispatcher.InvokeAsync(() => NavStatusText.Text = $"join {map} finished");
            }
            catch (Exception ex)
            {
                Log($"join {map} failed: {ex.Message}");
                _ = Dispatcher.InvokeAsync(() => NavStatusText.Text = $"join failed: {ex.Message}");
            }
            finally
            {
                _ = Dispatcher.InvokeAsync(() => JoinButton.IsEnabled = true);
            }
        });
    }

    private void JumpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null)
            return;
        string cell = JumpCellBox.Text?.Trim() ?? string.Empty;
        if (cell.Length == 0)
        {
            NavStatusText.Text = "enter a cell";
            return;
        }
        string pad = string.IsNullOrWhiteSpace(JumpPadBox.Text) ? "Spawn" : JumpPadBox.Text.Trim();
        JumpButton.IsEnabled = false;
        NavStatusText.Text = $"jumping to {cell} / {pad}...";
        _ = Task.Run(() =>
        {
            try
            {
                _bot.Map.Jump(cell, pad);
                _ = Dispatcher.InvokeAsync(() => NavStatusText.Text = $"jump {cell} / {pad} finished");
            }
            catch (Exception ex)
            {
                Log($"jump {cell} failed: {ex.Message}");
                _ = Dispatcher.InvokeAsync(() => NavStatusText.Text = $"jump failed: {ex.Message}");
            }
            finally
            {
                _ = Dispatcher.InvokeAsync(() => JumpButton.IsEnabled = true);
            }
        });
    }

    private void AcceptDrop_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null || (sender as FrameworkElement)?.DataContext is not DropRow row)
            return;
        Run($"accept drop #{row.ID}", () => _bot.Drops.Pickup(row.ID));
    }

    private void RejectDrop_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null || (sender as FrameworkElement)?.DataContext is not DropRow row)
            return;
        // Close exactly this pending drop by item ID in the bridge's local list (no server reject packet exists
        // headlessly); the bridge answers "true" and sends dropsRejected, which removes it from ScriptDrop's list.
        Run($"reject drop #{row.ID}", () =>
        {
            bool ok = _bot.Flash.Call<bool>("rejectDropById", row.ID);
            if (!ok)
                Log($"reject drop #{row.ID}: it was no longer pending");
        });
    }

    private void EquipItem_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null || (sender as FrameworkElement)?.DataContext is not ItemRow row)
            return;
        Run($"equip {row.Name}", () => _bot.Inventory.EquipItem(row.ID));
    }

    private void ToBank_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null || (sender as FrameworkElement)?.DataContext is not ItemRow row)
            return;
        Run($"bank {row.Name}", () =>
        {
            if (!_bot.Inventory.CanBank(row.Item))
            {
                Log($"{row.Name} cannot be banked (classes stay in the bag)");
                return;
            }
            if (!_bot.Inventory.ToBank(row.Item))
                Log($"bank {row.Name}: not moved (bag/bank state may be stale)");
        });
    }

    private void ToInventory_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null || (sender as FrameworkElement)?.DataContext is not ItemRow row)
            return;
        Run($"withdraw {row.Name}", () =>
        {
            if (!_bot.Bank.ToInventory(row.Item))
                Log($"withdraw {row.Name}: not moved (bank not loaded or bag full)");
        });
    }

    private void LoadBank_Click(object sender, RoutedEventArgs e)
    {
        if (_bot is null)
            return;
        Run("load bank", () => _bot.Bank.Load());
    }

    private void WikiItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ItemRow row)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(row.WikiUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log($"open wiki failed: {ex.Message}");
        }
    }
}
