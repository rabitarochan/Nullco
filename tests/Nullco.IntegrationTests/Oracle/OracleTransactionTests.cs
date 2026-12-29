using Nullco.IntegrationTests.Aggregates;

namespace Nullco.IntegrationTests.Oracle;

[Collection("Oracle")]
public sealed class OracleTransactionTests(OracleContainerFixture fixture) : TransactionTests
{
    protected override string ParameterPrefix => ":";

    protected override AggregateDatabase CreateDatabase() => new OracleAggregateDatabase(fixture);
}
