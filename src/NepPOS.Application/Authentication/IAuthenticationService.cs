using NepPOS.Domain.Entities;

namespace NepPOS.Application.Authentication;

/// <summary>
/// Abstraction over "how did this employee prove who they are".
/// Presentation layer depends only on this — never on a concrete
/// auth mechanism — so Fingerprint/Rfid can be added as new
/// implementations without touching Login.razor.
/// </summary>
public interface IAuthenticationService
{
    Task<AuthenticationResult> AuthenticateByPinAsync(string pin, CancellationToken cancellationToken = default);

    /// <summary>A scanned staff card (StaffCards). Fails for a code that isn't a card, an unknown or replaced card, or a person who can't sign in.</summary>
    Task<AuthenticationResult> AuthenticateByCardAsync(string code, CancellationToken cancellationToken = default) =>
        Task.FromResult(AuthenticationResult.Failure("Staff cards aren't available here."));
}

public sealed record AuthenticationResult(bool Succeeded, Employee? Employee, string? ErrorMessage)
{
    public static AuthenticationResult Success(Employee employee) => new(true, employee, null);
    public static AuthenticationResult Failure(string errorMessage) => new(false, null, errorMessage);
}