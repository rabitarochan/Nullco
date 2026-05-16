using Microsoft.CodeAnalysis.Text;
using Nullco.Models;

namespace Nullco.Tests.Models;

public class ModelEqualitySmokeTests
{
    [Fact]
    public void RepositoryModel_with_same_nested_data_is_equal()
    {
        var a = MakeRepository();
        var b = MakeRepository();

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void RepositoryModel_with_different_method_name_is_not_equal()
    {
        var a = MakeRepository();
        var b = MakeRepository(methodName: "FindOther");

        Assert.NotEqual(a, b);
    }

    private static RepositoryModel MakeRepository(string methodName = "FindById")
    {
        var location = new LocationInfo(
            "/path/Foo.cs",
            new TextSpan(0, 10),
            new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 10)));

        var method = new QueryMethodModel(
            MethodName: methodName,
            Sql: "SELECT 1",
            ReturnShape: new ReturnShape(ReturnShapeKind.Scalar, "int", IsAsync: false, IsNullable: false, IsCollection: false),
            Entity: null,
            Parameters: new EquatableArray<ParameterModel>(new[]
            {
                new ParameterModel("id", "int", ParameterKind.Scalar, IsNullable: false),
            }),
            SignatureParameters: new EquatableArray<MethodSignatureParameter>(new[]
            {
                new MethodSignatureParameter("id", "int", IsNullable: false, MethodSignatureParameterRole.Data, HasEnumeratorCancellation: false, DefaultValueLiteral: null),
            }),
            CancellationTokenParamName: null,
            TransactionParamName: null,
            DialectTypeName: null,
            Location: location);

        return new RepositoryModel(
            Namespace: "Sample",
            ClassName: "UserRepository",
            Accessibility: "public",
            ConnectionMemberName: "_connection",
            ConnectionMemberKind: "Field",
            DialectTypeName: null,
            Methods: new EquatableArray<QueryMethodModel>(new[] { method }),
            Diagnostics: EquatableArray<DiagnosticInfo>.Empty);
    }
}
