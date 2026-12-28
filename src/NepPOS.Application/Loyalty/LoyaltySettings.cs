namespace NepPOS.Application.Loyalty;

/// <summary>
/// Loyalty points (Manage → Promotions → Loyalty points). Every register of the business should have the same
/// numbers; the website's (Admin → Loyalty settings) should match too when the shop has one.
/// </summary>
public sealed record LoyaltySettings
{
    public bool Enabled { get; init; }

    /// <summary>Points for each whole dollar spent (1 = a $25.40 sale earns 25).</summary>
    public int PointsPerDollar { get; init; } = 1;

    /// <summary>What one point is worth when it's spent ($0.01 = 100 points pay $1).</summary>
    public decimal PointValue { get; init; } = 0.01m;

    /// <summary>The fewest points a customer can spend at once.</summary>
    public int MinimumToUse { get; init; } = 500;

    /// <summary>
    /// The shop's website gives the points (it already counts shopping in store). Registers then don't add points
    /// themselves; they show the website's balance and let customers spend it.
    /// </summary>
    public bool WebsiteGivesPoints { get; init; }
}

/// <summary>The sums, kept apart so they're easy to test.</summary>
public static class LoyaltyRules
{
    public const string Earned = "Earned";
    public const string Used = "Used";
    public const string Website = "Website";

    /// <summary>
    /// Points a sale earns (a refund: negative, so they're taken back): <paramref name="spend"/> in whole dollars ×
    /// the rate, plus the products' own bonus points. <paramref name="spend"/> leaves out gift cards, account payments
    /// and what was paid with points.
    /// </summary>
    public static int EarnedFor(decimal spend, int bonusPoints, LoyaltySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled || settings.WebsiteGivesPoints)
            return 0;
        return (int)decimal.Truncate(spend) * Math.Max(0, settings.PointsPerDollar) + bonusPoints;
    }

    /// <summary>What points are worth, down to the cent.</summary>
    public static decimal ValueOf(int points, LoyaltySettings settings) =>
        settings.PointValue <= 0 ? 0 : decimal.Round(points * settings.PointValue, 2, MidpointRounding.ToZero);

    /// <summary>Points that pay for an amount (rounded up, so points never pay for more than they're worth).</summary>
    public static int PointsFor(decimal amount, LoyaltySettings settings) =>
        settings.PointValue <= 0 ? int.MaxValue : (int)Math.Ceiling(amount / settings.PointValue);

    /// <summary>
    /// How much of <paramref name="due"/> a customer with <paramref name="balance"/> points can pay, and how many
    /// points that takes; or why they can't.
    /// </summary>
    public static (decimal Amount, int Points, string? Problem) Spend(int balance, decimal wanted, decimal due, LoyaltySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled || settings.PointValue <= 0)
            return (0, 0, "Loyalty points are off (Manage → Promotions).");
        if (balance < Math.Max(1, settings.MinimumToUse))
            return (0, 0, $"They have {balance:N0} points; at least {settings.MinimumToUse:N0} are needed to pay with points.");
        var amount = Math.Min(Math.Min(wanted <= 0 ? due : wanted, due), ValueOf(balance, settings));
        if (amount <= 0)
            return (0, 0, "Nothing is due.");
        var points = Math.Min(balance, PointsFor(amount, settings));
        return (amount, points, null);
    }
}
