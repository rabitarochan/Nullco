# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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

[0.1.0-preview.1]: https://github.com/rabitarochan/Nullco/releases/tag/v0.1.0-preview.1
