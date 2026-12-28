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
    // 実装側の宣言。 宣言側と同じ修飾子と型で書く。
    string Signature = "",
    EquatableArray<SqlToken> SqlTokens = default,
    string? DerivationFailureReason = null,
    // v3.2 PR#10: StartsWith/EndsWith/Contains 述語のための wrap parameter 群。
    // MethodEmitter が method body 冒頭で local var を emit し、 DbParameter にその値を bind する。
    EquatableArray<MethodNameQueryParser.DerivedWrapParameter> DerivedWrapParameters = default,
    // v3.2 PR#13: SQL が QueryDerivationParser によって組み立てられたか (= MethodNameQueryParser 経由)。
    // true の場合のみ Custom NamingConvention sentinel 化を適用する (inline [NullcoQuery] は対象外)。
    bool IsDerivedFromMethodName = false,
    // v3.2 PR#14: Stored Procedure 経路。 IsStoredProcedure=true の場合、 Sql は SP 名 (cmd.CommandText に直接代入)、
    // cmd.CommandType = StoredProcedure に切り替える。 並列に MultipleResultSetTuple 戻り値で複数 result set 読み出し。
    bool IsStoredProcedure = false,
    string? StoredProcedureName = null,
    // v3.2 PR#14: MultipleResultSetTuple 戻り値時の各 tuple element に対応する EntityShapeModel 配列。
    // ReturnShape.MultipleResultSetElementTypes と同じ長さ。 各要素は ReaderMappingEmitter に渡される。
    EquatableArray<EntityShapeModel> MultipleResultSetEntities = default,
    // v3.3 PR#16 H-10: method 側 [NullcoUseConnection("name")] で指定された接続名。
    // null → default 接続 (引数なし [NullcoConnection]) を使う。
    // 値あり → Repository の NamedConnections から名前一致するメンバーを引いて emit する。
    // 該当 name が見つからない場合は pipeline 側で NLC003 を発火し、 該当メソッドは emit スキップ。
    string? UseConnectionName = null,
    // v4: 集約 repository で集約ルートを返す query。 行の読み取りと関連の読み込みを実行時の Aggregates に任せる。
    bool ReturnsAggregate = false,
    // SQL の @(…) と {{if …}} の条件に書かれた C# の式。 無ければ null。
    QueryExpressionSet? Expressions = null);
