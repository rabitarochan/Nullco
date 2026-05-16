namespace Nullco.Models;

internal enum MethodSignatureParameterRole
{
    Data,
    CancellationToken,
    Transaction,
}

internal readonly record struct MethodSignatureParameter(
    string Name,
    string TypeFullName,
    bool IsNullable,
    MethodSignatureParameterRole Role,
    bool HasEnumeratorCancellation,
    string? DefaultValueLiteral);
