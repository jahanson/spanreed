using System.Globalization;

namespace Spanreed.Core.Items;

/// <summary>Display names for the game's item codes.</summary>
public static class ItemText
{
    /// <summary>Enum.ItemQuality: 0 Poor through 7 Heirloom.</summary>
    public static string Quality(long? quality) => quality switch
    {
        0 => "Poor",
        1 => "Common",
        2 => "Uncommon",
        3 => "Rare",
        4 => "Epic",
        5 => "Legendary",
        6 => "Artifact",
        7 => "Heirloom",
        _ => "",
    };

    /// <summary>Enum.ItemBind as WoW Forever defines it (1.60.1).</summary>
    public static string Bind(long? bind) => bind switch
    {
        1 => "Binds when picked up",
        2 => "Binds when equipped",
        3 => "Binds when used",
        4 => "Quest item",
        7 => "Binds to Battle.net account",
        _ => "",
    };

    /// <summary>The equip slot for an INVTYPE_ code, as the game's tooltip names it.</summary>
    public static string EquipSlot(string? code)
    {
        if (string.IsNullOrEmpty(code)) return "";
        return code switch
        {
            "INVTYPE_HEAD" => "Head",
            "INVTYPE_NECK" => "Neck",
            "INVTYPE_SHOULDER" => "Shoulder",
            "INVTYPE_BODY" => "Shirt",
            "INVTYPE_CHEST" or "INVTYPE_ROBE" => "Chest",
            "INVTYPE_WAIST" => "Waist",
            "INVTYPE_LEGS" => "Legs",
            "INVTYPE_FEET" => "Feet",
            "INVTYPE_WRIST" => "Wrist",
            "INVTYPE_HAND" => "Hands",
            "INVTYPE_FINGER" => "Finger",
            "INVTYPE_TRINKET" => "Trinket",
            "INVTYPE_CLOAK" => "Back",
            "INVTYPE_WEAPON" => "One-Hand",
            "INVTYPE_SHIELD" => "Off Hand",
            "INVTYPE_2HWEAPON" => "Two-Hand",
            "INVTYPE_WEAPONMAINHAND" => "Main Hand",
            "INVTYPE_WEAPONOFFHAND" => "Off Hand",
            "INVTYPE_HOLDABLE" => "Held In Off-hand",
            "INVTYPE_RANGED" or "INVTYPE_RANGEDRIGHT" => "Ranged",
            "INVTYPE_THROWN" => "Thrown",
            "INVTYPE_RELIC" => "Relic",
            "INVTYPE_TABARD" => "Tabard",
            "INVTYPE_BAG" => "Bag",
            "INVTYPE_QUIVER" => "Quiver",
            "INVTYPE_AMMO" => "Ammo",
            _ => TitleCase(code.StartsWith("INVTYPE_", StringComparison.Ordinal) ? code["INVTYPE_".Length..] : code),
        };
    }

    /// <summary>"bags", "bank", "equipped", "warband" and "loot" as shown to the player.</summary>
    public static string Place(string place) => place switch
    {
        "bags" => "Bags",
        "bank" => "Bank",
        "equipped" => "Equipped",
        InventoryScan.Warband => "Warband bank",
        ItemChange.Loot => "Looted",
        _ => TitleCase(place),
    };

    private static string TitleCase(string code)
    {
        var words = code.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
            words[i] = words[i][..1].ToUpperInvariant() + words[i][1..].ToLowerInvariant();
        return string.Join(' ', words);
    }

    /// <summary>A signed count with a real minus sign: "+2", "−5".</summary>
    public static string Signed(long delta) =>
        (delta >= 0 ? "+" : "−") + Math.Abs(delta).ToString("N0", CultureInfo.InvariantCulture);
}
