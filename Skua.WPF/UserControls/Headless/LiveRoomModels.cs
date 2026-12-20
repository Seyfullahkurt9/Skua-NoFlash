using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Models.Items;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skua.WPF.UserControls.Headless;

// ---- immutable poll snapshots (built on the poller thread) ----
public sealed record MonsterInfo(int MapID, int ID, string Name, string Cell, int HP, int MaxHP, bool Alive, bool IsTarget, bool InCurrentCell);
public sealed record PlayerRowInfo(string Name, int Level, int HP, int MaxHP, string Cell, string Pad, bool AFK, bool IsParty, bool IsSelf, string ClassName);
public sealed record QuestRowInfo(int ID, string Name, string Progress, string Requirements, bool CanComplete);
public sealed record DropRowInfo(int ID, string Name, int Quantity, bool Coins, bool Temp);
public sealed record ItemRowInfo(int ID, int CharItemID, string Name, int Quantity, string Category, bool Equipped, int Level, int EnhancementLevel, InventoryItem Item);
public sealed record SkillSlotInfo(int Slot, bool Present, string Name, string IconKey, int CooldownMs, int RemainingMs, int MP, bool IsOk, bool Locked, bool Auto, string Description)
{
    public static SkillSlotInfo Empty(int slot) => new(slot, false, string.Empty, string.Empty, 0, 0, 0, false, false, false, string.Empty);
}

public sealed class LiveRoomSnapshot
{
    public bool Connected { get; set; }
    public string ConnectionText { get; set; } = "Disconnected";
    public string Username { get; set; } = string.Empty;
    public string Server { get; set; } = string.Empty;
    public string Map { get; set; } = string.Empty;
    public int RoomID { get; set; }
    public string Cell { get; set; } = string.Empty;
    public string Pad { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    public int ClassRank { get; set; }
    public int Level { get; set; }
    public int HP { get; set; }
    public int MaxHP { get; set; }
    public int MP { get; set; }
    public int MaxMP { get; set; }
    public int Gold { get; set; }
    public int AC { get; set; }
    public bool ScriptRunning { get; set; }
    public string ScriptName { get; set; } = string.Empty;
    public bool BankLoaded { get; set; }
    public List<MonsterInfo> Monsters { get; set; } = new();
    public List<PlayerRowInfo> Players { get; set; } = new();
    public List<QuestRowInfo> Quests { get; set; } = new();
    public List<DropRowInfo> Drops { get; set; } = new();
    public List<ItemRowInfo> Inventory { get; set; } = new();
    public List<ItemRowInfo> Bank { get; set; } = new();
    public List<SkillSlotInfo> Skills { get; set; } = new();
}

// ---- category icon keys extracted once from AQW's Assets SWF into Assets/Hud/*.png ----
public static class ItemIconMap
{
    private static readonly Dictionary<string, string> ByCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sword"] = "iwsword",
        ["Axe"] = "iwaxe",
        ["Dagger"] = "iwdagger",
        ["Gun"] = "iwgun",
        ["HandGun"] = "iwgun",
        ["Rifle"] = "iwgun",
        ["Bow"] = "iwbow",
        ["Mace"] = "iwmace",
        ["Gauntlet"] = "iwclaws",
        ["Polearm"] = "iwpolearm",
        ["Staff"] = "iwstaff",
        ["Wand"] = "iwwand",
        ["Whip"] = "iwclaws",
        ["Class"] = "iiclass",
        ["Armor"] = "iwarmor",
        ["Helm"] = "iihelm",
        ["Cape"] = "iicape",
        ["Pet"] = "iipet",
        ["Amulet"] = "iicrystal",
        ["Necklace"] = "iicrystal",
        ["Note"] = "iibook",
        ["Resource"] = "iipack",
        ["Item"] = "iibag",
        ["Misc"] = "iipack",
        ["QuestItem"] = "iidesign",
        ["ServerUse"] = "iipack",
        ["House"] = "iiwall",
        ["WallItem"] = "iiwall",
        ["FloorItem"] = "iiwall",
        ["Enhancement"] = "iidesign",
    };

    /// <summary>Returns one of the 36 bundled category icon keys (Assets/Hud/&lt;key&gt;.png).</summary>
    public static string Resolve(InventoryItem? item)
    {
        if (item is null)
            return "iibag";

        string group = (item.ItemGroup ?? string.Empty).Trim();
        if (group.Equals("ar", StringComparison.OrdinalIgnoreCase) || group.Equals("class", StringComparison.OrdinalIgnoreCase))
            return "iiclass";
        if (group.Equals("ba", StringComparison.OrdinalIgnoreCase))
            return "iicape";
        if (group.Equals("he", StringComparison.OrdinalIgnoreCase))
            return "iihelm";
        if (group.Equals("pe", StringComparison.OrdinalIgnoreCase))
            return "iipet";
        if (group.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
            return ByCategory.TryGetValue((item.CategoryString ?? string.Empty).Trim(), out string? weaponKey) ? weaponKey : "iwsword";

        string category = (item.CategoryString ?? item.Category.ToString()).Trim();
        if (ByCategory.TryGetValue(category, out string? key))
            return key;
        return "iibag";
    }

    /// <summary>Broad filter bucket used by the Inventory/Bank drawers.</summary>
    public static string FilterGroup(InventoryItem? item)
    {
        if (item is null)
            return "Other";

        string group = (item.ItemGroup ?? string.Empty).Trim();
        if (group.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
            return "Weapon";
        if (group.Equals("ar", StringComparison.OrdinalIgnoreCase) || group.Equals("ba", StringComparison.OrdinalIgnoreCase) || group.Equals("he", StringComparison.OrdinalIgnoreCase))
            return "Armor";

        return item.Category switch
        {
            ItemCategory.Sword or ItemCategory.Axe or ItemCategory.Dagger or ItemCategory.Gun or ItemCategory.HandGun
                or ItemCategory.Rifle or ItemCategory.Bow or ItemCategory.Mace or ItemCategory.Gauntlet or ItemCategory.Polearm
                or ItemCategory.Staff or ItemCategory.Wand or ItemCategory.Whip => "Weapon",
            ItemCategory.Armor or ItemCategory.Helm or ItemCategory.Cape => "Armor",
            ItemCategory.Class => "Class",
            ItemCategory.Pet => "Pet",
            ItemCategory.Enhancement => "Enhancement",
            ItemCategory.House or ItemCategory.WallItem or ItemCategory.FloorItem => "House",
            ItemCategory.Item or ItemCategory.Note or ItemCategory.Resource or ItemCategory.Misc
                or ItemCategory.QuestItem or ItemCategory.ServerUse or ItemCategory.Unknown => "Item",
            _ => "Other",
        };
    }
}

// ---- observable row models (bound on the UI thread) ----
public sealed class MonsterCard : ObservableObject
{
    public int MapID { get; }
    public int ID { get; }
    private string _name = string.Empty;
    private string _cell = string.Empty;
    private int _hp;
    private int _maxHp;
    private bool _alive;
    private bool _isTarget;
    private bool _inCurrentCell;

    public MonsterCard(MonsterInfo i)
    {
        MapID = i.MapID;
        ID = i.ID;
        Update(i);
    }

    public string Name { get => _name; private set => SetProperty(ref _name, value); }
    public string Cell { get => _cell; private set { if (SetProperty(ref _cell, value)) OnPropertyChanged(nameof(CellText)); } }
    public int HP { get => _hp; private set { if (SetProperty(ref _hp, value)) { OnPropertyChanged(nameof(HpPercent)); OnPropertyChanged(nameof(HpPercentText)); OnPropertyChanged(nameof(HpText)); } } }
    public int MaxHP { get => _maxHp; private set { if (SetProperty(ref _maxHp, value)) { OnPropertyChanged(nameof(HpPercent)); OnPropertyChanged(nameof(HpPercentText)); OnPropertyChanged(nameof(HpText)); } } }
    public bool Alive { get => _alive; private set { if (SetProperty(ref _alive, value)) { OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(AttackText)); } } }
    public bool IsTarget { get => _isTarget; private set { if (SetProperty(ref _isTarget, value)) OnPropertyChanged(nameof(AttackText)); } }
    public bool InCurrentCell { get => _inCurrentCell; private set => SetProperty(ref _inCurrentCell, value); }
    public double HpPercent => MaxHP > 0 ? Math.Clamp(HP * 100.0 / MaxHP, 0, 100) : 0;
    public string HpPercentText => HpPercent.ToString("0", CultureInfo.InvariantCulture) + "%";
    public string HpText => string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0}", HP, MaxHP);
    public string StateText => Alive ? "ALIVE" : "DEAD";
    public string AttackText => !Alive ? string.Empty : IsTarget ? "TARGET" : "ATTACK";
    public string CellText => InCurrentCell ? $"cell {Cell} (here)" : $"cell {Cell}";

    public void Update(MonsterInfo i)
    {
        Name = (i.Name ?? string.Empty).Trim();
        Cell = i.Cell ?? string.Empty;
        HP = i.HP;
        MaxHP = i.MaxHP;
        Alive = i.Alive;
        IsTarget = i.IsTarget;
        InCurrentCell = i.InCurrentCell;
    }
}

public sealed class PlayerRow : ObservableObject
{
    public string Name { get; }
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
    private int _level;
    private int _hp;
    private int _maxHp;
    private string _cell = string.Empty;
    private string _pad = string.Empty;
    private bool _afk;
    private bool _isParty;
    private bool _isSelf;
    private string _className = string.Empty;

    public PlayerRow(PlayerRowInfo i)
    {
        Name = (i.Name ?? string.Empty).Trim();
        Update(i);
    }

    public int Level { get => _level; private set => SetProperty(ref _level, value); }
    public int HP { get => _hp; private set { if (SetProperty(ref _hp, value)) { OnPropertyChanged(nameof(HpPercent)); OnPropertyChanged(nameof(HpText)); } } }
    public int MaxHP { get => _maxHp; private set { if (SetProperty(ref _maxHp, value)) { OnPropertyChanged(nameof(HpPercent)); OnPropertyChanged(nameof(HpText)); } } }
    public string Cell { get => _cell; private set { if (SetProperty(ref _cell, value)) OnPropertyChanged(nameof(LocationText)); } }
    public string Pad { get => _pad; private set { if (SetProperty(ref _pad, value)) OnPropertyChanged(nameof(LocationText)); } }
    public bool AFK { get => _afk; private set => SetProperty(ref _afk, value); }
    public bool IsParty { get => _isParty; private set => SetProperty(ref _isParty, value); }
    public bool IsSelf { get => _isSelf; private set => SetProperty(ref _isSelf, value); }
    public string ClassName { get => _className; private set { if (SetProperty(ref _className, value)) OnPropertyChanged(nameof(ClassText)); } }
    public double HpPercent => MaxHP > 0 ? Math.Clamp(HP * 100.0 / MaxHP, 0, 100) : 0;
    public string HpText => string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0}", HP, MaxHP);
    public string LocationText => string.IsNullOrEmpty(Pad) ? $"cell {Cell}" : $"cell {Cell} / {Pad}";
    public string ClassText => string.IsNullOrEmpty(ClassName) ? "—" : ClassName;
    public string TagsText => string.Join(" · ", new[] { IsSelf ? "YOU" : null, IsParty ? "PARTY" : null, AFK ? "AFK" : null }.Where(x => x is not null));
    public bool HasTags => !string.IsNullOrEmpty(TagsText);

    public void Update(PlayerRowInfo i)
    {
        Level = i.Level;
        HP = i.HP;
        MaxHP = i.MaxHP;
        Cell = i.Cell ?? string.Empty;
        Pad = i.Pad ?? string.Empty;
        AFK = i.AFK;
        IsParty = i.IsParty;
        IsSelf = i.IsSelf;
        ClassName = (i.ClassName ?? string.Empty).Trim();
        OnPropertyChanged(nameof(TagsText));
        OnPropertyChanged(nameof(HasTags));
    }
}

public sealed class QuestRow : ObservableObject
{
    public int ID { get; }
    private string _name = string.Empty;
    private string _progress = string.Empty;
    private string _requirements = string.Empty;
    private bool _canComplete;

    public QuestRow(QuestRowInfo i)
    {
        ID = i.ID;
        Update(i);
    }

    public string Name { get => _name; private set => SetProperty(ref _name, value); }
    public string Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public string Requirements { get => _requirements; private set { if (SetProperty(ref _requirements, value)) OnPropertyChanged(nameof(RequirementsText)); } }
    public bool CanComplete { get => _canComplete; private set { if (SetProperty(ref _canComplete, value)) OnPropertyChanged(nameof(StateText)); } }
    public string IdText => $"#{ID}";
    public string StateText => CanComplete ? "READY TO TURN IN" : "IN PROGRESS";
    public string RequirementsText => string.IsNullOrWhiteSpace(Requirements) ? "No item requirements" : Requirements;

    public void Update(QuestRowInfo i)
    {
        Name = (i.Name ?? string.Empty).Trim();
        Progress = i.Progress ?? string.Empty;
        Requirements = i.Requirements ?? string.Empty;
        CanComplete = i.CanComplete;
    }
}

public sealed class DropRow : ObservableObject
{
    public int ID { get; }
    private string _name = string.Empty;
    private int _quantity;
    private string _flags = string.Empty;
    private bool _isCoins;
    private bool _isTemp;

    public DropRow(DropRowInfo i)
    {
        ID = i.ID;
        Update(i);
    }

    public string Name { get => _name; private set => SetProperty(ref _name, value); }
    public int Quantity { get => _quantity; private set { if (SetProperty(ref _quantity, value)) { OnPropertyChanged(nameof(Detail)); OnPropertyChanged(nameof(QuantityText)); } } }
    public string Flags { get => _flags; private set { if (SetProperty(ref _flags, value)) { OnPropertyChanged(nameof(Detail)); OnPropertyChanged(nameof(HasFlags)); } } }
    public bool IsCoins { get => _isCoins; private set => SetProperty(ref _isCoins, value); }
    public bool IsTemp { get => _isTemp; private set => SetProperty(ref _isTemp, value); }
    public bool HasFlags => !string.IsNullOrEmpty(Flags);
    public string IdText => $"#{ID}";
    public string QuantityText => $"x{Quantity}";
    public string Detail => $"{IdText} {QuantityText}{(string.IsNullOrEmpty(Flags) ? "" : $" · {Flags}")}";

    public void Update(DropRowInfo i)
    {
        Name = string.IsNullOrWhiteSpace(i.Name) ? $"(unnamed #{i.ID})" : i.Name.Trim();
        Quantity = i.Quantity;
        IsCoins = i.Coins;
        IsTemp = i.Temp;
        Flags = i.Coins ? "AC" : i.Temp ? "TEMP" : "";
    }
}

public sealed class ItemRow : ObservableObject
{
    public int ID { get; }
    public int CharItemID { get; }
    private string _name = string.Empty;
    private string _detail = string.Empty;
    private string _category = string.Empty;
    private string _categoryGroup = "Other";
    private string _iconKey = "iibag";
    private int _quantity;
    private int _level;
    private int _enhancementLevel;
    private bool _equipped;
    private InventoryItem _item;

    public ItemRow(ItemRowInfo i)
    {
        ID = i.ID;
        CharItemID = i.CharItemID;
        _item = i.Item;
        Update(i);
    }

    public InventoryItem Item { get => _item; private set { if (SetProperty(ref _item, value)) NotifyItemMeta(); } }
    public string Name { get => _name; private set { if (SetProperty(ref _name, value)) { OnPropertyChanged(nameof(WikiUrl)); OnPropertyChanged(nameof(Description)); } } }
    public string Detail { get => _detail; private set => SetProperty(ref _detail, value); }
    public string Category { get => _category; private set => SetProperty(ref _category, value); }
    public string CategoryGroup { get => _categoryGroup; private set => SetProperty(ref _categoryGroup, value); }
    public string IconKey { get => _iconKey; private set => SetProperty(ref _iconKey, value); }
    public int Quantity { get => _quantity; private set { if (SetProperty(ref _quantity, value)) OnPropertyChanged(nameof(QuantityText)); } }
    public int Level { get => _level; private set { if (SetProperty(ref _level, value)) OnPropertyChanged(nameof(LevelText)); } }
    public int EnhancementLevel { get => _enhancementLevel; private set { if (SetProperty(ref _enhancementLevel, value)) OnPropertyChanged(nameof(EnhancementText)); } }
    public bool Equipped { get => _equipped; private set { if (SetProperty(ref _equipped, value)) { OnPropertyChanged(nameof(Detail)); OnPropertyChanged(nameof(EquipText)); OnPropertyChanged(nameof(EquippedText)); } } }
    public bool IsAC => _item?.Coins ?? false;
    public bool IsMember => _item?.Upgrade ?? false;
    public string Description => _item?.Description ?? string.Empty;
    public string IdText => $"#{ID}";
    public string QuantityText => Quantity > 1 ? $"x{Quantity}" : string.Empty;
    public string LevelText => Level > 0 ? $"Lv {Level}" : string.Empty;
    public string EnhancementText => EnhancementLevel > 0 ? $"+{EnhancementLevel}" : string.Empty;
    public string EquippedText => Equipped ? "Equipped" : string.Empty;
    public string EquipText => Equipped ? "Equipped" : "Equip";
    public string WikiUrl => $"https://aqwwiki.wikidot.com/search:site/q/{Uri.EscapeDataString(string.IsNullOrWhiteSpace(Name) ? ID.ToString() : Name)}";

    public void Update(ItemRowInfo i)
    {
        Item = i.Item;
        Name = (i.Name ?? string.Empty).Trim();
        Equipped = i.Equipped;
        Quantity = i.Quantity;
        Level = i.Level;
        EnhancementLevel = i.EnhancementLevel;
        Category = string.IsNullOrWhiteSpace(i.Category) ? (i.Item?.Category.ToString() ?? "Unknown") : i.Category.Trim();
        CategoryGroup = ItemIconMap.FilterGroup(i.Item);
        IconKey = ItemIconMap.Resolve(i.Item);
        string qty = i.Quantity > 1 ? $" x{i.Quantity}" : "";
        string lvl = i.Level > 0 ? $" Lv{i.Level}" : "";
        string enh = i.EnhancementLevel > 0 ? $" +{i.EnhancementLevel}" : "";
        Detail = $"{Category}{qty}{lvl}{enh}{(Equipped ? " · equipped" : "")}";
        NotifyItemMeta();
    }

    private void NotifyItemMeta()
    {
        OnPropertyChanged(nameof(IsAC));
        OnPropertyChanged(nameof(IsMember));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(WikiUrl));
    }
}

public sealed class SkillSlot : ObservableObject
{
    public int Slot { get; }
    private bool _present;
    private string _name = string.Empty;
    private string _iconKey = string.Empty;
    private int _cooldownMs;
    private int _remainingMs;
    private int _mp;
    private bool _isOk;
    private bool _locked;
    private bool _auto;
    private string _description = string.Empty;

    public SkillSlot(int slot)
    {
        Slot = slot;
    }

    public string KeyText => Slot.ToString();
    public bool IsEmpty => !_present;
    public string Name { get => _name; private set { if (SetProperty(ref _name, value)) { OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(Tooltip)); } } }
    public string DisplayName => _present ? (string.IsNullOrWhiteSpace(_name) ? $"Skill {Slot}" : _name) : string.Empty;
    public string IconKey { get => _iconKey; private set => SetProperty(ref _iconKey, value); }
    public int CooldownMs { get => _cooldownMs; private set { if (SetProperty(ref _cooldownMs, value)) OnPropertyChanged(nameof(CooldownPercent)); } }
    public int RemainingMs { get => _remainingMs; private set { if (SetProperty(ref _remainingMs, value)) { OnPropertyChanged(nameof(IsOnCooldown)); OnPropertyChanged(nameof(CooldownPercent)); OnPropertyChanged(nameof(CooldownText)); OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(Tooltip)); } } }
    public int MP { get => _mp; private set { if (SetProperty(ref _mp, value)) { OnPropertyChanged(nameof(CostText)); OnPropertyChanged(nameof(Tooltip)); } } }
    public bool IsOk { get => _isOk; private set { if (SetProperty(ref _isOk, value)) { OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(IsLocked)); OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(Tooltip)); } } }
    public bool Locked { get => _locked; private set { if (SetProperty(ref _locked, value)) { OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(IsLocked)); OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(Tooltip)); } } }
    public bool Auto { get => _auto; private set => SetProperty(ref _auto, value); }
    public string Description { get => _description; private set { if (SetProperty(ref _description, value)) OnPropertyChanged(nameof(Tooltip)); } }

    public bool IsOnCooldown => _present && _remainingMs > 0;
    public bool IsLocked => _present && (!_isOk || _locked);
    public bool IsReady => _present && _remainingMs <= 0 && _isOk && !_locked;
    public double CooldownPercent => _cooldownMs > 0 ? Math.Clamp(_remainingMs * 100.0 / _cooldownMs, 0, 100) : 0;
    public string CooldownText => _remainingMs > 0 ? (_remainingMs / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "s" : string.Empty;
    public string CostText => _present && _mp > 0 ? $"{_mp} MP" : string.Empty;
    public string StateText => !_present ? string.Empty : IsLocked ? "LOCKED" : _remainingMs > 0 ? "COOLDOWN" : "READY";
    public string Tooltip
    {
        get
        {
            if (!_present)
                return $"Slot {Slot} · empty";
            string header = $"{DisplayName} · {StateText}";
            string cost = _mp > 0 ? $"{_mp} MP" : "No MP cost";
            string cd = _cooldownMs > 0 ? (_cooldownMs / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "s cooldown" : "No cooldown";
            string desc = string.IsNullOrWhiteSpace(_description) ? string.Empty : $"\n{_description}";
            return $"{header}\n{cost} · {cd}{desc}";
        }
    }

    public void Update(SkillSlotInfo i)
    {
        bool wasPresent = _present;
        _present = i.Present;
        Name = i.Present ? (i.Name ?? string.Empty).Trim() : string.Empty;
        IconKey = i.Present ? (i.IconKey ?? string.Empty).Trim() : string.Empty;
        CooldownMs = i.CooldownMs;
        RemainingMs = i.RemainingMs;
        MP = i.MP;
        IsOk = i.IsOk;
        Locked = i.Locked;
        Auto = i.Auto;
        Description = i.Present ? (i.Description ?? string.Empty).Trim() : string.Empty;
        if (wasPresent != _present)
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(IsLocked));
            OnPropertyChanged(nameof(IsOnCooldown));
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(Tooltip));
        }
    }
}
