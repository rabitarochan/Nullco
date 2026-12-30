# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **`Nullco.Transactions`**, a separate package that runs code in a transaction. `DbTransactionManager.RunAsync` commits when the code ends and rolls back when it throws. Nullco repositories, Dapper and plain `DbCommand` code join the same transaction without passing `DbTransaction` around. `RunInNewTransactionAsync` runs part of the code in an independent transaction, and `RunNestedAsync` runs it in a savepoint. An isolation level can be set. See [Transactions](docs/site/transactions.md).

## [0.2.0-preview.2] - 2026-12-29

### Added

- **Interface projections**: query methods can return an interface that lists only the properties you need. The generator writes the implementation and selects only those columns. Members with a body in the interface work as computed values. `[NullcoQuery]` methods can return such interfaces too.
- Interface and DTO projections can read an embedded value as a nested interface, class or record, such as `record OrderDestination(long Id, Address ShipTo)`.
- Diagnostic NLC023 reports an interface returned by `[NullcoQuery]` that cannot be implemented.
- **C# expressions in `[NullcoQuery]`**: write `@(currentUser.Id)` or `@(clock.GetUtcNow().AddDays(-days))` in the SQL. Expressions can use method arguments, repository members and anything the file imports. They are type-checked at build time and always sent as SQL parameters. See [Expressions](docs/site/expressions.md).
- `{{if …}}` accepts any C# condition, such as `{{if filter.Ids is { Count: > 0 }}}`. Existing conditions keep working.
- Diagnostic NLC024 reports an expression that cannot be used, at its position in the SQL.
- `[NullcoQuery]` methods can return a list, page or `IAsyncEnumerable` of single values, such as `List<int>` or `Page<string?>`. A single `Guid`, enum, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` or `byte[]` can be returned too.
- `[NullcoQuery]` and `[NullcoStoredProcedure]` methods can be written in nested and generic classes and in records. All containing types must be `partial`; NLC002 names the one that is not.
- Methods can return `ValueTask<T>`, `IReadOnlyList<T>`, `IEnumerable<T>`, `ICollection<T>` and similar interfaces that `List<T>` implements.

### Changed

- `@(` in the SQL of `[NullcoQuery]` now starts a C# expression. In `.sql` files it is an error (NLC024). If you use PostgreSQL's absolute value operator as `@(x)`, write `abs(x)` or `@ (x)` instead.
- A method whose return type is a non-nullable class, such as `User Get(int id)`, throws `InvalidOperationException` when no row is found. Previously it returned `null` despite its type. Declare `User?` to get `null`.
- A public settable property in the body of a positional record is now read as a column. Previously it silently kept its default value. Mark it with `[NullcoTransient]` if it is not a column. Collections are skipped. If the SQL does not return the column, reading a row throws.
- `SELECT *` followed by more columns, or combined with other column lists by `UNION`, is sent as written instead of being partly expanded.
- `[NullcoQuery]` methods send and read `DateOnly` and `TimeOnly` as date and time values on PostgreSQL, SQL Server and Oracle, not as text. If you store them in text columns there, change the column type or register an `INullcoTypeHandler`.

### Fixed

- NLC005, NLC013, NLC018 and NLC020 can be turned off or changed in severity with `.editorconfig`, and turned off with `#pragma warning disable`. Previously only `NoWarn` and `.globalconfig` had an effect. Errors that point at a line of your code follow the same settings.
- Async methods compile for .NET Framework and `netstandard2.0`. The generated code used `await using` on ADO.NET types that do not support it there (CS8417). It now uses `using` on those targets.
- `IN (@list)` and `{@name}` are expanded in SQL that contains `{{if}}`. Previously they were sent to the database as written.
- `INSERT …; SELECT last_insert_rowid()` and similar SQL (`SCOPE_IDENTITY()`, `OUTPUT INSERTED.id`) returns the selected value from `int`, `long` and `bool` methods. Previously it returned the number of affected rows.
- Methods derived from their names:
  - `FindByStatusAndAgeBetween(status, low, high)` and conditions that use the same property twice send each argument to the right condition.
  - A `null` argument for a nullable parameter matches rows where the column is `NULL`. This includes `DeleteBy…` methods, which previously deleted nothing for `null`.
  - `Containing`, `StartingWith` and `EndingWith` treat `%` and `_` in the argument as plain characters.
  - `FindByIdIn(ids)` works; the argument no longer has to be named `id`.
  - The SQL follows the `NullcoDialect` MSBuild property and the naming convention everywhere, including the table name, `WHERE` and `ORDER BY`.
- Properties inherited from a base class are read from results and sent as parameters. If the SQL does not return such a column, reading a row throws; mark the property with `[NullcoTransient]` if it is not a column.
- Values in an `IN (@list)` are converted like single values, so lists of `Guid`, `DateTime`, enums and types with an `INullcoTypeHandler` match on SQLite and other databases that store them in another form.
- Enums with a `long` or other non-`int` underlying type are no longer truncated when sent from a parameter object.
- `SELECT * … UNION SELECT *` lists the columns in the same order in every branch.
- An empty or `null` list in `IN (@list)` matches no rows on every database, and `NOT IN` matches all of them. Previously most databases reported a syntax error.
- `DateOnly`, `TimeOnly`, unsigned integers and `sbyte` work as arguments and columns on databases without matching types. `DateTimeOffset` with any offset can be sent to PostgreSQL.
- PostgreSQL accepts `null` arguments in SQL such as `@name IS NULL OR name = @name`.
- `null` can be saved to a `varbinary` column on SQL Server.
- An argument and a property of a parameter object can have the same name. The argument is used.
- SQL of a method that returns `Page<T>` may end with `;`.
- Methods that return a single `DateTime` work on SQLite.
- Very small `decimal` values and times without fractions of a second are read on SQLite.
- Arrays such as `long[] ids`, `params` arrays, `byte[]`, `object` and `in` parameters compile.
- Methods with any accessibility, and `virtual`, `override`, `sealed` and `new` methods, compile. The generated part repeats the declaration as you wrote it.
- Parameters may be named like a C# keyword (`@class`) or like a variable of the generated code (`cmd`, `reader`).
- Columns of enum, `DateOnly`, `DateTimeOffset`, `byte[]`, unsigned integer and `TimeSpan` types are read with every dialect.
- A class with a constructor may have read-only computed properties.
- Subqueries in `WHERE`, `EXISTS (SELECT …)`, `extract(year FROM x)` and similar SQL no longer cause NLC008.
- `@`, `:` and `{{` inside quoted identifiers, string literals and PostgreSQL `$$…$$` are left alone, and so are `@@IDENTITY` and variables declared with `DECLARE`. Previously they were reported as missing arguments or invalid conditions.
- Stored procedure methods can return tuples with named elements, and send enum arguments with their conversion.
- A `HashSet` of records still finds its elements after `Save` assigns their IDs.

## [0.2.0-preview.1] - 2026-12-27

### Added

- **Aggregate repositories in the style of Spring Data JDBC**: declare `ICrudRepository<T, TId>`, `IPagingAndSortingRepository<T, TId>`, `IQueryByExampleRepository<T>` or their async counterparts on a `partial` class and the generator implements them.
- **Mapping** for one-to-one, list, set, array and dictionary children (nested to any depth), embedded values, composite IDs, `AggregateReference<T, TId>`, sequences, read-only and insert-only columns, and immutable records.
- **Optimistic locking** (`[NullcoVersion]`), **auditing** (`[NullcoCreatedDate]` and related attributes), entity callbacks, lifecycle events and domain events through `AggregateContext`.
- **Query derivation on aggregates**, including nested properties, `IgnoreCase`, `Distinct`, `Limit`, `Sort`, `PageRequest`, `Slice<T>`, `IAsyncEnumerable<T>`, DTO projections and `[NullcoLock]`.
- **`Criteria` / `AggregateQuery`** for composing conditions in code, and **query by example**.
- **`NullcoTransaction`**, an ambient transaction that repositories and `[NullcoQuery]` methods join automatically.
- Derived queries on existing repositories accept `LessThan`, `GreaterThan`, `Before`, `After`, `True`, `False` and other Spring keywords.
- `[NullcoQuery]` methods that modify rows can return `bool` (whether any row changed).
- `Page<T>` has `TotalPages`, `HasNext`, `HasPrevious` and `Map`.
- Diagnostics NLC019 (aggregate cannot be mapped) and NLC020 (property is not persisted).
- Diagnostic NLC021 warns when a constant passed to `ORDER BY {@name}` is not a known column of the query. With `[NullcoLogger]`, values known only at run time are checked too and logged as warnings.
- `FindReferenced` / `FindReferencedAsync` read the aggregates behind `AggregateReference` properties together, and `FindMapById` / `FindMapByIdAsync` return aggregates keyed by ID. Both avoid one query per element (N+1).
- Diagnostic NLC022 warns when `FindById` is called for each element of a loop.

### Changed

- **Diagnostic IDs now start with `NLC` instead of `NULL`.** The numbers are the same, so `NULL005` is now `NLC005`. Replace the old IDs wherever you use them, such as `NoWarn`, `WarningsAsErrors`, `.globalconfig`, `.editorconfig` and `#pragma warning`. The old IDs no longer have any effect.
- **Generated code is written to be read and reviewed.** SQL appears as raw string literals with one clause per line (verbatim strings below C# 11), type names are short, and parameters, columns and constructor arguments are on separate lines. Tracing, metrics and logging moved into `NullcoQueryScope`.
- Aggregate repositories contain all their fixed SQL as constants, and those constants are what is executed. Only sorting, paging, the repeated rows of a multi-row `INSERT`, `IN` lists, `IS NULL` for nullable arguments, `Criteria` and `Example` are added at run time.
- `[NullcoQuery]` methods with a `bool` return type that run `INSERT`, `UPDATE`, `DELETE` or `MERGE` now execute as a modification. Previously the result was read as a scalar.
- Saving and deleting aggregates sends far fewer statements: child rows are inserted several per statement, and deletes cover up to 400 aggregates at once. In `SaveAll` and `DeleteAll`, the after-save and after-delete callbacks and events run once the batch has been written.

### Fixed

- Methods with a `bool?` parameter compile on dialects that store booleans as numbers.
- `Top` / `First` derived queries no longer emit `LIMIT` on SQL Server and Oracle.
- `[NullcoQuery]` parameters are bound by name on Oracle. ODP.NET binds them by position by default, so a method whose arguments were in a different order than the SQL silently used the wrong values.
- `Guid` parameters work on Oracle. They are sent as `byte[]` for `RAW(16)` columns, because ODP.NET rejects `Guid` values.
- Classes with a `[NullcoLogger]` member no longer fail to compile with CS8795.
- Implementations of partial methods no longer repeat default parameter values, which raised CS1066.

## [0.1.0-preview.1] - 2026-05-19

Initial public preview release.

### Added

- **Roslyn source generator** that expands the bodies of `partial` methods annotated with `[NullcoQuery]` / `[NullcoQueryFile]` at compile time.
- **Five dialects supported**: SQLite, PostgreSQL, SQL Server, MySQL, and Oracle (switch with the `NullcoDialect` MSBuild property).
- **Query derivation**: SQL is generated automatically from method names (`FindByIdAsync`, `CountByStatus`, `StartsWith`, and other BCL-aligned predicate names).
- **`Page<T>`** type for offset/limit pagination, with COUNT-wrap support across every dialect (including Oracle).
- **17 Roslyn analyzer rules** (NULL001–NULL011, NULL013, NULL016–NULL018) plus a code fix that repairs missing `partial` modifiers and similar issues directly from the IDE.
- **OpenTelemetry, `ILogger`, and Metrics instrumentation** via the `[NullcoLogger]` attribute and the `NullcoEmitObservability` MSBuild flag.
- **Full `async` + `CancellationToken` support**, including stripping the trailing `Async` suffix from derived method names.
- **Nullco.Abstractions** — a runtime type library separated into a satellite NuGet package (hosts `Page<T>` and related types).

### Notes

- The API is in preview; method signatures may change on the way to 1.0.
- Integration tests are expected to be run locally against PostgreSQL / SQL Server / Oracle in Docker; they are not executed in CI.

[Unreleased]: https://github.com/rabitarochan/Nullco/compare/v0.2.0-preview.2...HEAD
[0.2.0-preview.2]: https://github.com/rabitarochan/Nullco/compare/v0.2.0-preview.1...v0.2.0-preview.2
[0.2.0-preview.1]: https://github.com/rabitarochan/Nullco/compare/v0.1.0-preview.1...v0.2.0-preview.1
[0.1.0-preview.1]: https://github.com/rabitarochan/Nullco/releases/tag/v0.1.0-preview.1
