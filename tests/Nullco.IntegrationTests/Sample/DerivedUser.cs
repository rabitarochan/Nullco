using Nullco;

namespace Nullco.IntegrationTests.Sample;

[NullcoTable("users")]
public sealed record DerivedUser(int Id, string Name, string? Email);
