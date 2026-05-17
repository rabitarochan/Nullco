using Nullco.Parsing;

namespace Nullco.Models;

internal readonly record struct QueryMethodModel(
    string MethodName,
    string Sql,
    ReturnShape ReturnShape,
    EntityShapeModel? Entity,
    EquatableArray<ParameterModel> Parameters,
    EquatableArray<MethodSignatureParameter> SignatureParameters,
    string? CancellationTokenParamName,
    string? TransactionParamName,
    string? DialectTypeName,
    LocationInfo Location,
    EquatableArray<SqlToken> SqlTokens = default,
    string? DerivationFailureReason = null);
