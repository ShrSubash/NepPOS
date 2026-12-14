namespace NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;

/// <summary>
/// Represents a staff member authorized to operate the register.
/// PIN is stored as a salted hash — never plaintext.
/// </summary>
public sealed class Employee
{
    public int Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string PinHash { get; set; } = string.Empty;
    public string PinSalt { get; set; } = string.Empty;
    public EmployeeRole Role { get; set; }
    public bool IsActive { get; set; } = true;

    // Contact and payroll details (Manage → Staff & PINs). All optional.
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public DateOnly? StartDate { get; set; }

    /// <summary>Pay per hour, used only to estimate wages on Timesheets.</summary>
    public decimal? HourlyRate { get; set; }

    /// <summary>The emoji the person picked (Manage → Staff &amp; PINs), shown beside their name on the till and the customer display.</summary>
    public string? Avatar { get; set; }

    /// <summary>
    /// The person's id on every register of the store (shared through Head Office); <see cref="Id"/> is only this register's
    /// number. Empty on staff from before this version until they are first sent.
    /// </summary>
    public Guid SyncId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// SHA-256 (hex) of the person's staff card barcode (StaffCards), or null when they have none. Only the hash is kept,
    /// so the card's code can't be read back from the till.
    /// </summary>
    public string? CardHash { get; set; }

    /// <summary>When the person (name, role, PIN…) last changed, so the newest edit wins between registers.</summary>
    public DateTime UpdatedUtc { get; set; }
}