namespace NepPOS.Presentation.Register.Services;

/// <summary>One line on the customer display.</summary>
public sealed record DisplayLine(string Name, int Quantity, decimal Total);

/// <summary>
/// What the customer-facing screen shows. The register page puts the basket here as it changes, the tender panel
/// puts the payment result here, and the display window draws whatever is current. Shared by both windows.
/// </summary>
public sealed class CustomerDisplayState
{
    public enum DisplayMode { Idle, Selling, Paid }

    private readonly object _gate = new();

    public DisplayMode Mode { get; private set; } = DisplayMode.Idle;
    public IReadOnlyList<DisplayLine> Lines { get; private set; } = Array.Empty<DisplayLine>();
    public decimal Total { get; private set; }
    public decimal Savings { get; private set; }
    public decimal Paid { get; private set; }
    public decimal Change { get; private set; }

    /// <summary>"Sita", or null when nobody is signed in.</summary>
    public string? ServerName { get; private set; }
    public string? ServerAvatar { get; private set; }

    /// <summary>The customer's loyalty points while they're on the sale (null: no customer, or loyalty is off).</summary>
    public int? Points { get; private set; }

    public event Action? Changed;

    /// <summary>The basket as it is now. Ignored while the "thank you" screen is up, until the basket is cleared.</summary>
    public void ShowBasket(IReadOnlyList<DisplayLine> lines, decimal total, decimal savings)
    {
        ArgumentNullException.ThrowIfNull(lines);
        lock (_gate)
        {
            if (Mode == DisplayMode.Paid && lines.Count > 0)
                return;

            var mode = lines.Count == 0 ? DisplayMode.Idle : DisplayMode.Selling;
            if (mode == Mode && total == Total && savings == Savings && lines.SequenceEqual(Lines))
                return;   // nothing new: the register re-renders often

            (Mode, Lines, Total, Savings) = (mode, lines.ToList(), total, savings);
        }
        Changed?.Invoke();
    }

    /// <summary>The sale is paid: show the total, what was paid and the change.</summary>
    public void ShowPaid(decimal total, decimal paid, decimal change)
    {
        lock (_gate)
            (Mode, Total, Paid, Change) = (DisplayMode.Paid, total, paid, change);
        Changed?.Invoke();
    }

    /// <summary>Who is serving: their first name and picture, shown at the bottom of the display.</summary>
    public void ServedBy(string? fullName, string? avatar)
    {
        var first = string.IsNullOrWhiteSpace(fullName) ? null : fullName.Trim().Split(' ')[0];
        var picture = string.IsNullOrWhiteSpace(avatar) ? null : avatar;
        lock (_gate)
        {
            if (first == ServerName && picture == ServerAvatar)
                return;
            (ServerName, ServerAvatar) = (first, picture);
        }
        Changed?.Invoke();
    }

    /// <summary>The customer's points, shown under the total.</summary>
    public void ShowPoints(int? points)
    {
        lock (_gate)
        {
            if (points == Points)
                return;
            Points = points;
        }
        Changed?.Invoke();
    }

    /// <summary>Hospitality: the order number of the sale just paid, shown with "Thank you". Null = none.</summary>
    public int? OrderNumber { get; private set; }

    /// <summary>"Order 23 is ready": shown over everything until <see cref="CalledUntilUtc"/>.</summary>
    public int? CalledOrder { get; private set; }
    public DateTime CalledUntilUtc { get; private set; }

    public void ShowOrderNumber(int? number)
    {
        lock (_gate)
            OrderNumber = number;
        Changed?.Invoke();
    }

    /// <summary>Calls an order on the customer display for <paramref name="seconds"/>.</summary>
    public void CallOrder(int number, int seconds = 60)
    {
        lock (_gate)
            (CalledOrder, CalledUntilUtc) = (number, DateTime.UtcNow.AddSeconds(seconds));
        Changed?.Invoke();
    }

    /// <summary>Back to the welcome screen (new sale started with an empty basket).</summary>
    public void Clear()
    {
        lock (_gate)
            (Mode, Lines, Total, Savings, Paid, Change, OrderNumber) = (DisplayMode.Idle, Array.Empty<DisplayLine>(), 0, 0, 0, 0, null);
        Changed?.Invoke();
    }
}
