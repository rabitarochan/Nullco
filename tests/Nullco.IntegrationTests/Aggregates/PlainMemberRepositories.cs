using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Nullco.Abstractions;

namespace Nullco.IntegrationTests.Aggregates;

/// <summary>集約ではない repository のメソッド名クエリ。</summary>
public interface IPlainMemberQueries
{
    List<Member> FindByAgeLessThan(int age);

    List<Member> FindByAgeLessThanEqual(int age);

    List<Member> FindByAgeGreaterThan(int age);

    List<Member> FindByAgeGreaterThanEqual(int age);

    List<Member> FindByAgeBefore(int age);

    List<Member> FindByAgeAfter(int age);

    List<Member> FindByIsActiveTrue();

    List<Member> FindByIsActiveFalse();

    List<Member> FindByNameStartingWith(string name);

    List<Member> FindByNameEndingWith(string name);

    List<Member> FindByNameContaining(string name);

    List<Member> FindByEmailNull();

    List<Member> FindByEmailNotNull();

    List<Member> FindByAgeBetween(int low, int high);

    List<Member> FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(int age);

    List<Member> FindByNameOrAge(string name, int age);

    List<Member> Top2ByAgeGreaterThan(int age);

    List<Member> Top2ByAgeGreaterThanOrderByAgeDesc(int age);

    Member? FirstByIsActive(bool isActive);

    Page<Member> FindByAgeGreaterThanOrderById(int age, int pageSize, int pageIndex);

    List<Member> FindByIsActiveAndAgeBetween(bool isActive, int low, int high);

    List<Member> FindByNameOrName(string name, string other);

    List<Member> FindByEmail(string? email);

    List<Member> FindByEmailNot(string? email);

    Page<Member> FindByEmailOrderByName(string? email, int pageSize, int pageIndex);

    List<Member> FindByAgeIn(IReadOnlyList<int> ages);

    int CountByAgeGreaterThan(int age);

    int DeleteByAgeLessThan(int age);
}

[NullcoDialect("Sqlite")]
public partial class SqlitePlainMemberRepository(DbConnection connection) : IPlainMemberQueries
{
    private readonly DbConnection _connection = connection;

    public partial List<Member> FindByAgeLessThan(int age);

    public partial List<Member> FindByAgeLessThanEqual(int age);

    public partial List<Member> FindByAgeGreaterThan(int age);

    public partial List<Member> FindByAgeGreaterThanEqual(int age);

    public partial List<Member> FindByAgeBefore(int age);

    public partial List<Member> FindByAgeAfter(int age);

    public partial List<Member> FindByIsActiveTrue();

    public partial List<Member> FindByIsActiveFalse();

    public partial List<Member> FindByNameStartingWith(string name);

    public partial List<Member> FindByNameEndingWith(string name);

    public partial List<Member> FindByNameContaining(string name);

    public partial List<Member> FindByEmailNull();

    public partial List<Member> FindByEmailNotNull();

    public partial List<Member> FindByAgeBetween(int low, int high);

    public partial List<Member> FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(int age);

    public partial List<Member> FindByNameOrAge(string name, int age);

    public partial List<Member> Top2ByAgeGreaterThan(int age);

    public partial List<Member> Top2ByAgeGreaterThanOrderByAgeDesc(int age);

    public partial Member? FirstByIsActive(bool isActive);

    public partial Page<Member> FindByAgeGreaterThanOrderById(int age, int pageSize, int pageIndex);

    public partial List<Member> FindByIsActiveAndAgeBetween(bool isActive, int low, int high);

    public partial List<Member> FindByNameOrName(string name, string other);

    public partial List<Member> FindByEmail(string? email);

    public partial List<Member> FindByEmailNot(string? email);

    public partial Page<Member> FindByEmailOrderByName(string? email, int pageSize, int pageIndex);

    public partial List<Member> FindByAgeIn(IReadOnlyList<int> ages);

    public partial int CountByAgeGreaterThan(int age);

    public partial int DeleteByAgeLessThan(int age);
}

[NullcoDialect("PostgreSql")]
public partial class PostgreSqlPlainMemberRepository(DbConnection connection) : IPlainMemberQueries
{
    private readonly DbConnection _connection = connection;

    public partial List<Member> FindByAgeLessThan(int age);

    public partial List<Member> FindByAgeLessThanEqual(int age);

    public partial List<Member> FindByAgeGreaterThan(int age);

    public partial List<Member> FindByAgeGreaterThanEqual(int age);

    public partial List<Member> FindByAgeBefore(int age);

    public partial List<Member> FindByAgeAfter(int age);

    public partial List<Member> FindByIsActiveTrue();

    public partial List<Member> FindByIsActiveFalse();

    public partial List<Member> FindByNameStartingWith(string name);

    public partial List<Member> FindByNameEndingWith(string name);

    public partial List<Member> FindByNameContaining(string name);

    public partial List<Member> FindByEmailNull();

    public partial List<Member> FindByEmailNotNull();

    public partial List<Member> FindByAgeBetween(int low, int high);

    public partial List<Member> FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(int age);

    public partial List<Member> FindByNameOrAge(string name, int age);

    public partial List<Member> Top2ByAgeGreaterThan(int age);

    public partial List<Member> Top2ByAgeGreaterThanOrderByAgeDesc(int age);

    public partial Member? FirstByIsActive(bool isActive);

    public partial Page<Member> FindByAgeGreaterThanOrderById(int age, int pageSize, int pageIndex);

    public partial List<Member> FindByIsActiveAndAgeBetween(bool isActive, int low, int high);

    public partial List<Member> FindByNameOrName(string name, string other);

    public partial List<Member> FindByEmail(string? email);

    public partial List<Member> FindByEmailNot(string? email);

    public partial Page<Member> FindByEmailOrderByName(string? email, int pageSize, int pageIndex);

    public partial List<Member> FindByAgeIn(IReadOnlyList<int> ages);

    public partial int CountByAgeGreaterThan(int age);

    public partial int DeleteByAgeLessThan(int age);
}

[NullcoDialect("MySql")]
public partial class MySqlPlainMemberRepository(DbConnection connection) : IPlainMemberQueries
{
    private readonly DbConnection _connection = connection;

    public partial List<Member> FindByAgeLessThan(int age);

    public partial List<Member> FindByAgeLessThanEqual(int age);

    public partial List<Member> FindByAgeGreaterThan(int age);

    public partial List<Member> FindByAgeGreaterThanEqual(int age);

    public partial List<Member> FindByAgeBefore(int age);

    public partial List<Member> FindByAgeAfter(int age);

    public partial List<Member> FindByIsActiveTrue();

    public partial List<Member> FindByIsActiveFalse();

    public partial List<Member> FindByNameStartingWith(string name);

    public partial List<Member> FindByNameEndingWith(string name);

    public partial List<Member> FindByNameContaining(string name);

    public partial List<Member> FindByEmailNull();

    public partial List<Member> FindByEmailNotNull();

    public partial List<Member> FindByAgeBetween(int low, int high);

    public partial List<Member> FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(int age);

    public partial List<Member> FindByNameOrAge(string name, int age);

    public partial List<Member> Top2ByAgeGreaterThan(int age);

    public partial List<Member> Top2ByAgeGreaterThanOrderByAgeDesc(int age);

    public partial Member? FirstByIsActive(bool isActive);

    public partial Page<Member> FindByAgeGreaterThanOrderById(int age, int pageSize, int pageIndex);

    public partial List<Member> FindByIsActiveAndAgeBetween(bool isActive, int low, int high);

    public partial List<Member> FindByNameOrName(string name, string other);

    public partial List<Member> FindByEmail(string? email);

    public partial List<Member> FindByEmailNot(string? email);

    public partial Page<Member> FindByEmailOrderByName(string? email, int pageSize, int pageIndex);

    public partial List<Member> FindByAgeIn(IReadOnlyList<int> ages);

    public partial int CountByAgeGreaterThan(int age);

    public partial int DeleteByAgeLessThan(int age);
}

[NullcoDialect("SqlServer")]
public partial class SqlServerPlainMemberRepository(DbConnection connection) : IPlainMemberQueries
{
    private readonly DbConnection _connection = connection;

    public partial List<Member> FindByAgeLessThan(int age);

    public partial List<Member> FindByAgeLessThanEqual(int age);

    public partial List<Member> FindByAgeGreaterThan(int age);

    public partial List<Member> FindByAgeGreaterThanEqual(int age);

    public partial List<Member> FindByAgeBefore(int age);

    public partial List<Member> FindByAgeAfter(int age);

    public partial List<Member> FindByIsActiveTrue();

    public partial List<Member> FindByIsActiveFalse();

    public partial List<Member> FindByNameStartingWith(string name);

    public partial List<Member> FindByNameEndingWith(string name);

    public partial List<Member> FindByNameContaining(string name);

    public partial List<Member> FindByEmailNull();

    public partial List<Member> FindByEmailNotNull();

    public partial List<Member> FindByAgeBetween(int low, int high);

    public partial List<Member> FindByAgeGreaterThanAndIsActiveTrueOrderByNameDesc(int age);

    public partial List<Member> FindByNameOrAge(string name, int age);

    public partial List<Member> Top2ByAgeGreaterThan(int age);

    public partial List<Member> Top2ByAgeGreaterThanOrderByAgeDesc(int age);

    public partial Member? FirstByIsActive(bool isActive);

    public partial Page<Member> FindByAgeGreaterThanOrderById(int age, int pageSize, int pageIndex);

    public partial List<Member> FindByIsActiveAndAgeBetween(bool isActive, int low, int high);

    public partial List<Member> FindByNameOrName(string name, string other);

    public partial List<Member> FindByEmail(string? email);

    public partial List<Member> FindByEmailNot(string? email);

    public partial Page<Member> FindByEmailOrderByName(string? email, int pageSize, int pageIndex);

    public partial List<Member> FindByAgeIn(IReadOnlyList<int> ages);

    public partial int CountByAgeGreaterThan(int age);

    public partial int DeleteByAgeLessThan(int age);
}
