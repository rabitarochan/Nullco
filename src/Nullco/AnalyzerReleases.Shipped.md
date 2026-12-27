## Release 1.0.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL001 | Nullco   | Error    | Method must be partial
NULL002 | Nullco   | Error    | Class must be partial
NULL003 | Nullco   | Error    | DbConnection unresolved
NULL004 | Nullco   | Error    | SQL placeholder unmatched
NULL005 | Nullco   | Warning  | Parameter unused in SQL
NULL006 | Nullco   | Error    | Unsupported return type
NULL007 | Nullco   | Error    | Multiple DbTransaction parameters
NULL008 | Nullco   | Error    | Entity column unresolved
NULL009 | Nullco   | Error    | Empty NullcoQuery SQL
NULL010 | Nullco   | Error    | Collection outside IN clause
NULL011 | Nullco   | Error    | Dialect not registered
NULL012 | Nullco   | Warning  | int return for SELECT-like SQL
NULL013 | Nullco   | Warning  | Query Derivation could not parse method

## Release 2.0.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL016 | Nullco   | Error    | NullcoQueryFile file not found in AdditionalFiles
NULL017 | Nullco   | Error    | Dynamic WHERE syntax error
NULL018 | Nullco   | Warning  | DbParameter should be annotated with [NullcoOutput]

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL012 | Nullco   | Warning  | int return for SELECT-like SQL (descriptor and emit logic removed in v3.0)

## Release 3.0.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL019 | Nullco   | Error    | Aggregate repository cannot be generated
NULL020 | Nullco   | Warning  | Property is not persisted
NULL021 | Nullco   | Warning  | ORDER BY argument names an unknown column
NULL022 | Nullco   | Warning  | Aggregates are read one at a time in a loop
