using NepPOS.Domain.Entities;

namespace NepPOS.Application.Customers;

/// <summary>Customer birthdays: noticed at the till when they're on a sale, and listed by month on Manage → Customers.</summary>
public static class CustomerBirthday
{
    /// <summary>Their birthday in <paramref name="year"/> (29 February is the 28th in other years).</summary>
    public static DateOnly InYear(DateOnly birthday, int year) =>
        birthday.Month == 2 && birthday.Day == 29 && !DateTime.IsLeapYear(year)
            ? new DateOnly(year, 2, 28)
            : new DateOnly(year, birthday.Month, birthday.Day);

    /// <summary>Days until their next birthday: 0 = today. Null when not known.</summary>
    public static int? DaysUntil(DateOnly? birthday, DateOnly today)
    {
        if (birthday is not { } b)
            return null;
        var next = InYear(b, today.Year);
        if (next < today)
            next = InYear(b, today.Year + 1);
        return next.DayNumber - today.DayNumber;
    }

    /// <summary>Days since their birthday, when it was in the last week (0 = today). Null otherwise.</summary>
    public static int? DaysSince(DateOnly? birthday, DateOnly today)
    {
        if (birthday is not { } b)
            return null;
        var last = InYear(b, today.Year);
        if (last > today)
            last = InYear(b, today.Year - 1);
        var days = today.DayNumber - last.DayNumber;
        return days <= 6 ? days : null;
    }

    /// <summary>What the cashier sees when the customer is put on a sale, or null when it isn't near their birthday.</summary>
    public static string? Note(Customer customer, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(customer);
        var until = DaysUntil(customer.Birthday, today);
        if (until == 0)
            return "🎂 It's their birthday today!";
        if (until is { } soon && soon <= 7)
            return $"🎂 Birthday in {soon} day{(soon == 1 ? "" : "s")}.";
        if (DaysSince(customer.Birthday, today) is { } ago && ago > 0)
            return $"🎂 Birthday was {ago} day{(ago == 1 ? "" : "s")} ago.";
        return null;
    }

    /// <summary>A believable birthday: not in the future, and not more than 120 years ago.</summary>
    public static bool IsValid(DateOnly birthday, DateOnly today) =>
        birthday <= today && birthday > today.AddYears(-120);
}

/// <summary>Trade (wholesale) prices: a second price on a product, for customers marked as trade.</summary>
public static class TradePricing
{
    /// <summary>The price each for this customer: the trade price when they're trade and the product has one.</summary>
    public static decimal PriceFor(Product product, bool tradeCustomer)
    {
        ArgumentNullException.ThrowIfNull(product);
        return tradeCustomer && product.TradePrice is { } trade && trade > 0 ? trade : product.Price;
    }

    /// <summary>A trade price that makes sense: more than 0 and not more than the normal price. Null = none.</summary>
    public static string? Problem(decimal? tradePrice, decimal price) =>
        tradePrice switch
        {
            null => null,
            <= 0 => "The trade price must be more than $0 (or leave it empty).",
            var t when t > price => "The trade price is more than the normal price.",
            _ => null
        };
}

/// <summary>Age-restricted items (tobacco, vapes, alcohol): the cashier confirms the customer is old enough.</summary>
public static class AgeCheck
{
    public const int MinimumAge = 18;

    /// <summary>The latest birthday someone can have to buy today: born on or before this date.</summary>
    public static DateOnly BornOnOrBefore(DateOnly today, int age = MinimumAge) => today.AddYears(-age);

    /// <summary>Whether someone born on <paramref name="birthday"/> is old enough today.</summary>
    public static bool IsOldEnough(DateOnly birthday, DateOnly today, int age = MinimumAge) =>
        birthday <= BornOnOrBefore(today, age);
}
