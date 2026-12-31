namespace Pse.Shared;

/// <summary>A rule said no. Carries a stable code for clients and an HTTP status for the API layer.</summary>
public sealed class DomainException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    public static DomainException NotFound(string what) => new(404, "not_found", $"{what} was not found.");
    public static DomainException Conflict(string code, string message) => new(409, code, message);
    public static DomainException Invalid(string code, string message) => new(422, code, message);
}
