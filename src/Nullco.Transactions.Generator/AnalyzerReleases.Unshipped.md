; Unshipped analyzer rules

### New Rules

Rule ID | Category            | Severity | Notes
--------|---------------------|----------|------
NLT001  | Nullco.Transactions | Error    | Class with transactional methods cannot be wrapped
NLT002  | Nullco.Transactions | Error    | Transactional method is not called through an interface
NLT003  | Nullco.Transactions | Error    | Method does not end when its transaction should
NLT004  | Nullco.Transactions | Warning  | Transactional method is called inside its class without a transaction
NLT005  | Nullco.Transactions | Warning  | Class with transactional methods is used without its transactions
NLT006  | Nullco.Transactions | Error    | NoRollbackFor contains a type that is not an exception
