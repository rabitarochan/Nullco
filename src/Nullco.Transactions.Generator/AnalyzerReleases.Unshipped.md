; Unshipped analyzer rules

### New Rules

Rule ID | Category            | Severity | Notes
--------|---------------------|----------|------
NLT001  | Nullco.Transactions | Error    | Transactional method must be a partial method without a body
NLT002  | Nullco.Transactions | Error    | Body of a transactional method not found
NLT003  | Nullco.Transactions | Error    | DbTransactionManager cannot be determined
NLT004  | Nullco.Transactions | Error    | Method does not end when its transaction should
NLT005  | Nullco.Transactions | Warning  | Body of a transactional method is called directly
NLT006  | Nullco.Transactions | Error    | NoRollbackFor contains a type that is not an exception
