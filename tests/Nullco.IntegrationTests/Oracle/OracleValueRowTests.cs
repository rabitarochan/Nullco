using System.Data.Common;
using Nullco.IntegrationTests.Aggregates;

namespace Nullco.IntegrationTests.Oracle;

[Collection("Oracle")]
[Trait("Category", "Docker")]
public sealed class OracleValueRowTests(OracleContainerFixture fixture) : ValueRowTests
{
    protected override AggregateDatabase CreateDatabase() => new OracleAggregateDatabase(fixture);

    protected override IValueRowQueries Queries(DbConnection connection) => new OracleValueRowRepository(connection);

    protected override string Schema => """
        DROP TABLE IF EXISTS value_rows;
        CREATE TABLE value_rows (
            id NUMBER(19) PRIMARY KEY, held DATE NULL, clock INTERVAL DAY TO SECOND NULL, moment TIMESTAMP WITH TIME ZONE NULL, qty NUMBER(19) NULL, big NUMBER(20) NULL,
            small NUMBER(3) NULL, kind NUMBER(10) NULL, token RAW(16) NULL, data BLOB NULL, note VARCHAR2(50) NULL)
        """;
}
