using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Nullco.Attributes;
using System.Text;

namespace Nullco;

[Generator(LanguageNames.CSharp)]
public class NullcoSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static ctx =>
        {
            ctx.AddSource(
                AttributeSource.FileName,
                SourceText.From(AttributeSource.Source, Encoding.UTF8));
        });
    }
}
