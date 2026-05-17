### Removed Rules
Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL012 | Nullco   | Warning  | int return for SELECT-like SQL (descriptor and emit logic removed in v3.0)

### New Rules
Rule ID | Category | Severity | Notes
--------|----------|----------|------
NULL016 | Nullco   | Error    | NullcoQueryFile file not found in AdditionalFiles
NULL017 | Nullco   | Error    | Dynamic WHERE syntax error
NULL018 | Nullco   | Warning  | DbParameter should be annotated with [NullcoOutput]
