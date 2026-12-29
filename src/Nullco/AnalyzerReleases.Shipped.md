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
NLC001  | Nullco   | Error    | Method must be partial
NLC002  | Nullco   | Error    | Class must be partial
NLC003  | Nullco   | Error    | DbConnection unresolved
NLC004  | Nullco   | Error    | SQL placeholder unmatched
NLC005  | Nullco   | Warning  | Parameter unused in SQL
NLC006  | Nullco   | Error    | Unsupported return type
NLC007  | Nullco   | Error    | Multiple DbTransaction parameters
NLC008  | Nullco   | Error    | Entity column unresolved
NLC009  | Nullco   | Error    | Empty NullcoQuery SQL
NLC010  | Nullco   | Error    | Collection outside IN clause
NLC011  | Nullco   | Error    | Dialect not registered
NLC013  | Nullco   | Warning  | Query Derivation could not parse method
NLC016  | Nullco   | Error    | NullcoQueryFile file not found in AdditionalFiles
NLC017  | Nullco   | Error    | Dynamic WHERE syntax error
NLC018  | Nullco   | Warning  | DbParameter should be annotated with [NullcoOutput]
NLC019  | Nullco   | Error    | Aggregate repository cannot be generated
NLC020  | Nullco   | Warning  | Property is not persisted
NLC021  | Nullco   | Warning  | ORDER BY argument names an unknown column
NLC022  | Nullco   | Warning  | Aggregates are read one at a time in a loop

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL001 | Nullco   | Error    | Renamed to NLC001
NULL002 | Nullco   | Error    | Renamed to NLC002
NULL003 | Nullco   | Error    | Renamed to NLC003
NULL004 | Nullco   | Error    | Renamed to NLC004
NULL005 | Nullco   | Warning  | Renamed to NLC005
NULL006 | Nullco   | Error    | Renamed to NLC006
NULL007 | Nullco   | Error    | Renamed to NLC007
NULL008 | Nullco   | Error    | Renamed to NLC008
NULL009 | Nullco   | Error    | Renamed to NLC009
NULL010 | Nullco   | Error    | Renamed to NLC010
NULL011 | Nullco   | Error    | Renamed to NLC011
NULL013 | Nullco   | Warning  | Renamed to NLC013
NULL016 | Nullco   | Error    | Renamed to NLC016
NULL017 | Nullco   | Error    | Renamed to NLC017
NULL018 | Nullco   | Warning  | Renamed to NLC018

## Release 3.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
NLC023  | Nullco   | Error    | Projection interface cannot be implemented
NLC024  | Nullco   | Error    | Expression in SQL is not valid
