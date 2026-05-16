using System.Data.Common;
using Nullco;

namespace Nullco.IntegrationTests.Sample;

[NullcoDialect("Sqlite")]
public partial class TypedRepository
{
    private readonly DbConnection _connection;

    public TypedRepository(DbConnection connection) => _connection = connection;

    [NullcoQuery("""
        INSERT INTO typed_entities
            (id, status, external_id, date_of_birth, start_time, created_at, optional_status, optional_external_id)
        VALUES
            (@id, @status, @externalId, @dateOfBirth, @startTime, @createdAt, @optionalStatus, @optionalExternalId)
        """)]
    public partial int Insert(
        int id,
        AccountStatus status,
        System.Guid externalId,
        System.DateOnly dateOfBirth,
        System.TimeOnly startTime,
        System.DateTimeOffset createdAt,
        AccountStatus? optionalStatus,
        System.Guid? optionalExternalId);

    [NullcoQuery("""
        SELECT id, status, external_id, date_of_birth, start_time, created_at, optional_status, optional_external_id
        FROM typed_entities WHERE id = @id
        """)]
    public partial TypedEntity? FindById(int id);

    [NullcoQuery("""
        SELECT id, status, external_id, date_of_birth, start_time, created_at, optional_status, optional_external_id
        FROM typed_entities ORDER BY id
        """)]
    public partial System.Collections.Generic.List<TypedEntity> All();
}
