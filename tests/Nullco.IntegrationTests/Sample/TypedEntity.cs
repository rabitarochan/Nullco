namespace Nullco.IntegrationTests.Sample;

public enum AccountStatus
{
    Active = 1,
    Suspended = 2,
    Closed = 3,
}

public sealed record TypedEntity(
    int Id,
    AccountStatus Status,
    System.Guid ExternalId,
    System.DateOnly DateOfBirth,
    System.TimeOnly StartTime,
    System.DateTimeOffset CreatedAt,
    AccountStatus? OptionalStatus,
    System.Guid? OptionalExternalId);
