using Nullco;

namespace Nullco.IntegrationTests.Sample;

[NullcoTable("articles")]
public sealed record Article(int Id, string Title, string Status, string Category);
