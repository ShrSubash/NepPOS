namespace NepPOS.Domain.Enums;

/// <summary>
/// What happened at the register. Stored as text, so new event types can be added
/// at any time without renumbering or a data migration.
/// </summary>
public enum JournalEventType
{
    SignIn,
    SignOut,
    SaleCompleted,
    SaleVoided,
    LineRemoved,
    CardDeclined,
    CardOutcomeUnknown,
    SaleSaveFailed,
    NoSale,
    DrawerOpened,
    ReceiptReprinted,
    SettingsChanged,

    /// <summary>A refund or exchange saved (the money went back to the customer, or the difference was paid).</summary>
    RefundCompleted,

    /// <summary>The Sunday / public holiday surcharge was taken off a sale.</summary>
    SurchargeRemoved,

    /// <summary>Stock written off (ullages): Amount = its value at cost.</summary>
    WastageRecorded,

    /// <summary>A sale put on hold (Amount = its total), and one recalled.</summary>
    SaleHeld,
    SaleRecalled,

    /// <summary>A cashier gave a discount by hand (Amount = how much); promotions aren't journalled.</summary>
    DiscountGiven,

    /// <summary>A stocktake posted: stock set to what was counted (Amount = the difference at cost).</summary>
    StocktakePosted,

    /// <summary>A website order completed (Amount = what was rung up) or cancelled at the register.</summary>
    WebOrderCompleted,
    WebOrderCancelled,

    /// <summary>Stock sent to (Amount = its value at cost) or received from another store.</summary>
    TransferSent,
    TransferReceived,

    /// <summary>X reading printed: running totals since the last Z, nothing reset.</summary>
    XReport,

    /// <summary>Day closed. InvoiceNumber = last invoice included, so the next report starts after it.</summary>
    ZReport,

    /// <summary>Staff added or changed on Manage → Staff &amp; PINs (a PIN change says whose, never the PIN).</summary>
    StaffChanged,

    /// <summary>Someone started or finished a shift (Timesheets), or a manager corrected one.</summary>
    ClockIn,
    ClockOut,
    ShiftCorrected,

    /// <summary>A held sale deleted without being sold (customer never came back), with the reason. Amount = its total.</summary>
    HeldSaleDeleted,

    /// <summary>A manager approved something for a cashier mid-sale (their staff card or PIN).</summary>
    ManagerApproved,

    /// <summary>An item's price changed on a sale (old and new price, reason, who approved).</summary>
    PriceChanged,

    /// <summary>SMS offers sent (Manage → SMS offers): how many, the text, and who sent them.</summary>
    SmsSent,

    /// <summary>An 18+ item: the cashier confirmed the customer's age, or didn't sell it.</summary>
    AgeChecked,

    /// <summary>A lay-by was started or cancelled (payments and collection are on their sales).</summary>
    Layby
}
