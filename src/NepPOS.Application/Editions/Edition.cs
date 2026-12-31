namespace NepPOS.Application.Editions;

/// <summary>
/// How much of NepPOS this till shows (Manage → Till options → Edition). Nothing is deleted when it changes:
/// switching back shows everything again, with its data.
/// </summary>
public enum Edition
{
    /// <summary>Shops: everything except the café and restaurant features.</summary>
    Retail = 0,

    /// <summary>Just selling: products, customers, gift cards, staff and reports. For a small shop or market stall.</summary>
    Lite = 1,

    /// <summary>Cafés and restaurants: everything in Retail, plus tables, kitchen dockets and order numbers.</summary>
    Hospitality = 2
}

/// <summary>What each edition shows. The Manage menu and the sale screen ask here, so one place decides.</summary>
public static class EditionRules
{
    /// <summary>Manage pages a Lite till doesn't show (by their address).</summary>
    private static readonly HashSet<string> NotInLite = new(StringComparer.OrdinalIgnoreCase)
    {
        "manage/modifiers", "manage/suppliers", "manage/wastage", "manage/stocktake", "manage/purchase-orders",
        "manage/labels", "manage/transfers", "manage/promotions", "manage/debtors", "manage/billing",
        "manage/timesheets", "manage/staff-activity", "manage/sms", "manage/surcharges", "manage/laybys",
        "manage/hospitality"
    };

    /// <summary>Manage pages only a Hospitality till shows.</summary>
    private static readonly HashSet<string> HospitalityOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "manage/hospitality"
    };

    public static IReadOnlyList<Edition> All { get; } = new[] { Edition.Lite, Edition.Retail, Edition.Hospitality };

    public static string Label(Edition edition) => edition switch
    {
        Edition.Lite => "Lite",
        Edition.Hospitality => "Hospitality",
        _ => "Retail"
    };

    public static string Describe(Edition edition) => edition switch
    {
        Edition.Lite => "Just selling: products, customers, gift cards, staff and reports. Fewer buttons for a small shop or stall.",
        Edition.Hospitality => "Cafés and restaurants: everything in Retail, plus tables, kitchen and bar dockets, order numbers and tips.",
        _ => "Shops and groceries: stock, suppliers, promotions, accounts, lay-by and trade prices."
    };

    /// <summary>Whether a Manage page (its address, e.g. "manage/stocktake") is shown on this edition.</summary>
    public static bool Shows(Edition edition, string? href)
    {
        if (href is null)
            return true;
        if (HospitalityOnly.Contains(href) && edition != Edition.Hospitality)
            return false;
        return edition != Edition.Lite || !NotInLite.Contains(href);
    }

    /// <summary>Lay-by and trade prices: shops, not Lite.</summary>
    public static bool HasLayby(Edition edition) => edition != Edition.Lite;

    public static bool HasTradePrices(Edition edition) => edition != Edition.Lite;

    /// <summary>Tables, kitchen dockets, order numbers and tips.</summary>
    public static bool HasHospitality(Edition edition) => edition == Edition.Hospitality;
}
