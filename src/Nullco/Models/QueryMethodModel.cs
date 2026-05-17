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
    string? DerivationFailureReason = null,
    // v3.2 PR#10: StartsWith/EndsWith/Contains 述語のための wrap parameter 群。
    // MethodEmitter が method body 冒頭で local var を emit し、 DbParameter にその値を bind する。
    EquatableArray<MethodNameQueryParser.DerivedWrapParameter> DerivedWrapParameters = default,
    // v3.2 PR#13: SQL が QueryDerivationParser によって組み立てられたか (= MethodNameQueryParser 経由)。
    // true の場合のみ Custom NamingConvention sentinel 化を適用する (inline [NullcoQuery] は対象外)。
    bool IsDerivedFromMethodName = false);
