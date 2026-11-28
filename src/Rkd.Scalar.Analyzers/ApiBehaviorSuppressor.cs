using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Rkd.Scalar.Analyzers
{
    /// <summary>
    /// Suppresses AV0014 ("Add [ApiController] to the controller or assembly", from Asp.Versioning) on controllers that
    /// already have the API behavior through an attribute derived from <c>[ApiController]</c>, such as <c>[ApiModule]</c>.
    /// <para>
    /// The analyzer of Asp.Versioning compares the attribute by its exact name, while ASP.NET Core (and the
    /// <c>ApiBehaviorSpecification</c> of API versioning itself) accept any attribute implementing
    /// <c>IApiBehaviorMetadata</c> on the controller, on a base class or on the assembly. That is the rule applied here, so
    /// the warning stays wherever the API behavior is really missing.
    /// </para>
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ApiBehaviorSuppressor : DiagnosticSuppressor
    {
        internal const string SuppressedId = "AV0014";

        private const string ApiBehaviorMetadata = "Microsoft.AspNetCore.Mvc.Infrastructure.IApiBehaviorMetadata";

        internal static readonly SuppressionDescriptor Rule = new(
            id: "RKDSCALAR0001",
            suppressedDiagnosticId: SuppressedId,
            justification: "The controller already has the API behavior: an attribute derived from [ApiController] (such as [ApiModule]) is on it, on a base class or on the assembly.");

        public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = ImmutableArray.Create(Rule);

        public override void ReportSuppressions(SuppressionAnalysisContext context)
        {
            if (context.Compilation.GetTypeByMetadataName(ApiBehaviorMetadata) is not { } apiBehavior)
                return;

            var onTheAssembly = HasApiBehavior(context.Compilation.Assembly.GetAttributes(), apiBehavior);

            foreach (var diagnostic in context.ReportedDiagnostics)
            {
                if (diagnostic.Id != SuppressedId)
                    continue;

                if (onTheAssembly || DeclaredType(context, diagnostic) is { } type && HasApiBehavior(type, apiBehavior))
                    context.ReportSuppression(Suppression.Create(Rule, diagnostic));
            }
        }

        /// <summary>The class AV0014 points at (its name).</summary>
        private static INamedTypeSymbol? DeclaredType(SuppressionAnalysisContext context, Diagnostic diagnostic)
        {
            if (diagnostic.Location.SourceTree is not { } tree)
                return null;

            var declaration = tree.GetRoot(context.CancellationToken)
                .FindNode(diagnostic.Location.SourceSpan)
                .AncestorsAndSelf()
                .OfType<BaseTypeDeclarationSyntax>()
                .FirstOrDefault();

            return declaration is null
                ? null
                : context.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) as INamedTypeSymbol;
        }

        private static bool HasApiBehavior(INamedTypeSymbol type, INamedTypeSymbol apiBehavior)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (HasApiBehavior(current.GetAttributes(), apiBehavior))
                    return true;
            }

            return false;
        }

        private static bool HasApiBehavior(ImmutableArray<AttributeData> attributes, INamedTypeSymbol apiBehavior)
            => attributes.Any(attribute => attribute.AttributeClass is { } attributeClass
                && attributeClass.AllInterfaces.Contains(apiBehavior, SymbolEqualityComparer.Default));
    }
}
