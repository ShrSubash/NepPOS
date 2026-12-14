using NepPOS.Domain.Enums;

namespace NepPOS.Application.Authentication;

/// <summary>A staff member as shown on Manage → Staff &amp; PINs. The PIN itself is never read back.</summary>
public sealed record StaffMember(
    int Id,
    string FullName,
    EmployeeRole Role,
    bool IsActive,
    bool UsesStartingPin,
    string? Phone = null,
    string? Email = null,
    DateOnly? StartDate = null,
    decimal? HourlyRate = null,
    string? Avatar = null,
    bool HasCard = false);

/// <summary>What a manager types about a person. Phone, email, start date and pay are optional.</summary>
public sealed record StaffProfile(
    string FullName,
    EmployeeRole Role,
    string? Phone = null,
    string? Email = null,
    DateOnly? StartDate = null,
    decimal? HourlyRate = null,
    string? Avatar = null);

/// <summary>Who is making the change (the signed-in manager or owner).</summary>
public sealed record StaffActor(int Id, EmployeeRole Role);

/// <summary>The outcome of a staff change, in words the manager can act on.</summary>
public sealed record StaffResult(bool Succeeded, string Message)
{
    public static StaffResult Done(string message) => new(true, message);
    public static StaffResult Refused(string message) => new(false, message);
}

/// <summary>Add staff, change their name, role and PIN, and turn sign-in off when someone leaves.</summary>
public interface IStaffService
{
    Task<IReadOnlyList<StaffMember>> ListAsync(CancellationToken cancellationToken = default);

    Task<StaffResult> AddAsync(StaffActor actor, StaffProfile profile, string pin, CancellationToken cancellationToken = default);

    Task<StaffResult> UpdateAsync(StaffActor actor, int employeeId, StaffProfile profile, bool isActive, CancellationToken cancellationToken = default);

    Task<StaffResult> SetPinAsync(StaffActor actor, int employeeId, string pin, CancellationToken cancellationToken = default);

    /// <summary>True on a new till: nobody can sign in yet, so the sign-in screen asks for the owner.</summary>
    Task<bool> NeedsFirstOwnerAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates the first owner on a new till. Refused once anyone exists (so it can't be used to get in later).</summary>
    Task<StaffResult> CreateFirstOwnerAsync(string fullName, string pin, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the person a new staff card (any old card stops working) and returns its code, to print now: the till keeps
    /// only its hash. Same rules as changing their PIN.
    /// </summary>
    Task<(StaffResult Result, string? Code)> IssueCardAsync(StaffActor actor, int employeeId, CancellationToken cancellationToken = default) =>
        Task.FromResult<(StaffResult, string?)>((StaffResult.Refused("Staff cards aren't available here."), null));

    /// <summary>Takes the person's card away: it stops working.</summary>
    Task<StaffResult> RemoveCardAsync(StaffActor actor, int employeeId, CancellationToken cancellationToken = default) =>
        Task.FromResult(StaffResult.Refused("Staff cards aren't available here."));

    /// <summary>Queues every staff member for the store's other tills (harmless to repeat). Returns how many.</summary>
    Task<int> ShareAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
}

/// <summary>
/// The rules for staff and PINs, kept apart from the database so they're easy to test.
///
/// Sign-in is by PIN alone, so every PIN must belong to one person. Staff are never deleted (their sales point at
/// them); someone who leaves has sign-in turned off. Managers look after cashiers and supervisors; only an owner
/// adds or changes managers and owners, so nobody can promote themselves. There is always at least one owner who
/// can sign in.
/// </summary>
public static class StaffRules
{
    public const int MinPinLength = 4;
    public const int MaxPinLength = 6;   // the sign-in pad takes up to 6 digits
    public const int MaxNameLength = 200;

    /// <summary>The PINs a new register starts with. Shown as a warning until they're changed.</summary>
    public static readonly IReadOnlyList<string> StartingPins = new[] { "123456", "1111" };

    /// <summary>Why a PIN can't be used, or null when it's fine.</summary>
    public static string? PinProblem(string? pin)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length < MinPinLength || pin.Length > MaxPinLength || !pin.All(char.IsAsciiDigit))
            return $"A PIN is {MinPinLength} to {MaxPinLength} digits.";
        if (pin.Distinct().Count() == 1)
            return "Choose a PIN that isn't one digit repeated.";
        if (IsRun(pin, +1) || IsRun(pin, -1))
            return "Choose a PIN that isn't a run like 1234 or 4321.";
        return null;
    }

    /// <summary>Why a name can't be used, or null when it's fine.</summary>
    public static string? NameProblem(string? fullName)
    {
        var name = fullName?.Trim() ?? "";
        if (name.Length == 0) return "Enter the person's name.";
        if (name.Length > MaxNameLength) return $"Names are up to {MaxNameLength} characters.";
        return null;
    }

    /// <summary>The pictures staff can pick to show beside their name (one tap; no uploads to look after).</summary>
    public static readonly IReadOnlyList<string> Avatars = new[]
    {
        "😀", "😎", "🤩", "🥳", "😇", "🙂", "🤗", "😺", "🐶", "🐼", "🦊", "🐯",
        "🦁", "🐨", "🐸", "🐧", "🦋", "🌸", "🌻", "🌈", "⭐", "🔥", "⚡", "🍀",
        "🍎", "🥭", "🍜", "☕", "🧁", "🎵", "⚽", "🏏", "🚀", "💎", "👑", "🙏"
    };

    public const int MaxPhoneLength = 40;
    public const int MaxEmailLength = 200;
    public const decimal MaxHourlyRate = 1000m;

    /// <summary>Why the optional details can't be saved, or null when they're fine.</summary>
    public static string? DetailsProblem(StaffProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var phone = profile.Phone?.Trim() ?? "";
        var email = profile.Email?.Trim() ?? "";
        if (phone.Length > MaxPhoneLength || phone.Any(c => !(char.IsAsciiDigit(c) || c is ' ' or '+' or '(' or ')' or '-')))
            return "Enter the phone number with digits only, e.g. 0412 345 678.";
        if (email.Length > MaxEmailLength || (email.Length > 0 && (!email.Contains('@') || email.StartsWith('@') || email.EndsWith('@') || email.Contains(' '))))
            return "Check the email address.";
        if (profile.Avatar is { Length: > 0 } avatar && !Avatars.Contains(avatar))
            return "Pick one of the pictures.";
        if (profile.HourlyRate is < 0 or > MaxHourlyRate)
            return $"The hourly rate is between $0 and ${MaxHourlyRate:0}.";
        return null;
    }

    /// <summary>Owners look after everyone; managers look after cashiers and supervisors.</summary>
    public static bool CanManage(EmployeeRole actor, EmployeeRole target) =>
        actor == EmployeeRole.Owner || (actor >= EmployeeRole.Manager && target < EmployeeRole.Manager);

    /// <summary>The roles this person may give to someone.</summary>
    public static IReadOnlyList<EmployeeRole> AssignableRoles(EmployeeRole actor) =>
        Enum.GetValues<EmployeeRole>().Where(role => CanManage(actor, role)).ToList();

    public static string Describe(EmployeeRole role) => role switch
    {
        EmployeeRole.Cashier => "Cashier",
        EmployeeRole.ShiftSupervisor => "Supervisor",
        EmployeeRole.Manager => "Manager",
        EmployeeRole.Owner => "Owner",
        _ => role.ToString()
    };

    private static bool IsRun(string pin, int step)
    {
        for (var i = 1; i < pin.Length; i++)
            if (pin[i] - pin[i - 1] != step)
                return false;
        return true;
    }
}
