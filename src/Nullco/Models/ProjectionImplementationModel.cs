namespace Nullco.Models;

/// <summary>projection の interface を実装する record。 <paramref name="Name"/> は emit 時に repository の中で重ならないよう調整する。</summary>
internal sealed record ProjectionImplementationModel(
    string InterfaceTypeName,
    string Name,
    EquatableArray<ProjectionPropertyModel> Properties);

/// <param name="TypeName"><c>global::</c> と null 許容の印を含む型名。</param>
internal readonly record struct ProjectionPropertyModel(string TypeName, string Name);
