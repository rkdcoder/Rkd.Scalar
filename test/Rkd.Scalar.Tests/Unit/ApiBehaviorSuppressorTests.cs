using System.Collections.Immutable;
using System.Reflection;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Rkd.Scalar.Analyzers;

namespace Rkd.Scalar.Tests.Unit
{
    /// <summary>
    /// AV0014 of Asp.Versioning ("Add [ApiController] to the controller or assembly") compares the attribute by its exact
    /// name, so every [ApiModule] controller got it although [ApiModule] is an [ApiController]. The suppressor of the
    /// package removes it there and only there: the real analyzer runs on a sample compilation.
    /// </summary>
    public class ApiBehaviorSuppressorTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private const string ControllersSource = """
            using Microsoft.AspNetCore.Mvc;
            using Rkd.Scalar;

            [ApiModule("module")]
            public class ModuleController : ControllerBase { }

            public class PlainController : ControllerBase { }

            [ApiController]
            public class ExplicitController : ControllerBase { }

            public sealed class OwnApiAttribute : ApiControllerAttribute { }

            [OwnApi]
            public class OwnAttributeController : ControllerBase { }

            [ApiModule("base")]
            public abstract class ModuleBaseController : ControllerBase { }

            public class InheritedController : ModuleBaseController { }

            public class ViewsController : Controller { }
            """;

        private static IEnumerable<MetadataReference> References() =>
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(File.Exists)
                .Select(path => MetadataReference.CreateFromFile(path));

        private static DiagnosticAnalyzer MissingApiBehaviorAnalyzer()
        {
            var path = typeof(ApiBehaviorSuppressorTests).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "AspVersioningApiAnalyzers")
                .Value!;

            var type = Assembly.LoadFrom(path).GetType("Asp.Versioning.Analyzers.MissingApiBehaviorAnalyzer", throwOnError: true)!;

            return (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
        }

        /// <summary>AV0014 per class name: whether it stayed (false) or was suppressed (true).</summary>
        private static async Task<Dictionary<string, bool>> Av0014Async(string source, params DiagnosticSuppressor[] suppressors)
        {
            var compilation = CSharpCompilation.Create(
                "Sample",
                [CSharpSyntaxTree.ParseText(source, cancellationToken: Ct)],
                References(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            compilation.GetDiagnostics(Ct).Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();

            var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(MissingApiBehaviorAnalyzer()).AddRange(suppressors);
            var options = new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([]), onAnalyzerException: null, concurrentAnalysis: false,
                logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: true);

            var diagnostics = await compilation.WithAnalyzers(analyzers, options).GetAnalyzerDiagnosticsAsync(Ct);

            return diagnostics
                .Where(d => d.Id == ApiBehaviorSuppressor.SuppressedId)
                .ToDictionary(d => d.Location.SourceTree!.GetText(Ct).ToString(d.Location.SourceSpan), d => d.IsSuppressed);
        }

        [Fact]
        public async Task WithoutTheSuppressor_EveryControllerWithoutTheExactAttributeGetsAv0014()
        {
            var av0014 = await Av0014Async(ControllersSource);

            av0014.Should().BeEquivalentTo(new Dictionary<string, bool>
            {
                ["ModuleController"] = false,
                ["PlainController"] = false,
                ["OwnAttributeController"] = false,
                ["InheritedController"] = false
            });
        }

        [Fact]
        public async Task Suppressed_WhereTheApiBehaviorComesFromADerivedAttribute()
        {
            var av0014 = await Av0014Async(ControllersSource, new ApiBehaviorSuppressor());

            av0014.Should().BeEquivalentTo(new Dictionary<string, bool>
            {
                ["ModuleController"] = true,
                ["OwnAttributeController"] = true,
                ["InheritedController"] = true,
                // No API behavior at all: the warning stays.
                ["PlainController"] = false
            });
        }

        [Fact]
        public async Task Suppressed_WhenADerivedAttributeIsOnTheAssembly()
        {
            const string source = """
                using System;
                using Microsoft.AspNetCore.Mvc;

                [assembly: OwnApi]

                [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class)]
                public sealed class OwnApiAttribute : ApiControllerAttribute { }

                public class PlainController : ControllerBase { }
                """;

            var av0014 = await Av0014Async(source, new ApiBehaviorSuppressor());

            av0014.Should().BeEquivalentTo(new Dictionary<string, bool> { ["PlainController"] = true });
        }
    }
}
