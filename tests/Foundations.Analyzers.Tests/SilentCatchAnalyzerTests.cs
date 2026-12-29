using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Foundations.Analyzers.Tests;

public sealed class SilentCatchAnalyzerTests
{
    private static readonly ImmutableArray<MetadataReference> BaseReferences = BuildMetadataReferences();

    [Fact]
    public void Descriptor_declares_FND001_warning_with_remediation_guidance()
    {
        var analyzer = new SilentCatchAnalyzer();
        var descriptor = Assert.Single(analyzer.SupportedDiagnostics);

        Assert.Equal("FND001", descriptor.Id);
        Assert.Equal(DiagnosticSeverity.Warning, descriptor.DefaultSeverity);
        Assert.True(descriptor.IsEnabledByDefault);
        Assert.Contains("#pragma warning disable FND001", descriptor.Description.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllowedCases))]
    public async Task Allowed_catch_blocks_produce_no_FND001(string name, string methodBody)
    {
        _ = name;
        var diagnostics = await AnalyzeAsync(WrapInHarness(methodBody));

        Assert.Empty(diagnostics);
    }

    [Theory]
    [MemberData(nameof(DisallowedCases))]
    public async Task Disallowed_catch_blocks_report_FND001(string name, string methodBody, string expectedCaughtType)
    {
        _ = name;
        var diagnostics = await AnalyzeAsync(WrapInHarness(methodBody));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(SilentCatchAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(
            $"Catch block swallows {expectedCaughtType} without rethrowing or observing the exception",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Pragma_warning_disable_suppresses_FND001_locally()
    {
        const string body = """
            try
            {
                Risky();
            }
            #pragma warning disable FND001 // best-effort cleanup of temp file
            catch (IOException)
            {
            }
            #pragma warning restore FND001
            return null;
            """;

        var diagnostics = await AnalyzeAsync(WrapInHarness(body));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Pragma_restore_re_enables_FND001_for_subsequent_catches()
    {
        const string body = """
            try
            {
                Risky();
            }
            #pragma warning disable FND001 // best-effort cleanup
            catch (IOException)
            {
            }
            #pragma warning restore FND001

            try
            {
                Risky();
            }
            catch (FormatException)
            {
                return null;
            }
            return null;
            """;

        var diagnostics = await AnalyzeAsync(WrapInHarness(body));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(SilentCatchAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Equal(
            "Catch block swallows FormatException without rethrowing or observing the exception",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Nested_silent_catch_inside_valid_outer_catch_still_reports_FND001()
    {
        const string body = """
            try
            {
                Risky();
            }
            catch (IOException ex)
            {
                Log(ex);
                try
                {
                    Risky();
                }
                catch (FormatException)
                {
                }
                return null;
            }
            return null;
            """;

        var diagnostics = await AnalyzeAsync(WrapInHarness(body));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(
            "Catch block swallows FormatException without rethrowing or observing the exception",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    public static TheoryData<string, string> AllowedCases() => new()
    {
        {
            "bare rethrow",
            """
            try { Risky(); }
            catch { throw; }
            return null;
            """
        },
        {
            "typed bare rethrow after cleanup",
            """
            try { Risky(); }
            catch (IOException) { Cleanup(); throw; }
            return null;
            """
        },
        {
            "wrap and rethrow with inner exception",
            """
            try { Risky(); }
            catch (IOException ex) { throw new InvalidOperationException("wrapped", ex); }
            return null;
            """
        },
        {
            "throw new without binding",
            """
            try { Risky(); }
            catch (IOException) { throw new InvalidOperationException("failed"); }
            return null;
            """
        },
        {
            "throw expression in catch body",
            """
            string? fallback = null;
            try { Risky(); }
            catch (IOException) { return fallback ?? throw new InvalidOperationException("failed"); }
            return null;
            """
        },
        {
            "log exception then return null",
            """
            try { Risky(); }
            catch (IOException ex) { Log(ex); return null; }
            return null;
            """
        },
        {
            "log exception message then return string",
            """
            try { Risky(); }
            catch (IOException ex) { Log(ex.Message); return ""; }
            return null;
            """
        },
        {
            "return typed failure carrying exception message",
            """
            try { Risky(); }
            catch (IOException ex) { return new StepResult(false, ex.Message); }
            return null;
            """
        },
        {
            "capture exception in callback inside catch body",
            """
            try { Risky(); }
            catch (IOException ex) { Enqueue(() => Log(ex)); return null; }
            return null;
            """
        },
        {
            "when filter and catch body both reference exception",
            """
            try { Risky(); }
            catch (Exception ex) when (ex is IOException) { Log(ex); return null; }
            return null;
            """
        },
    };

    public static TheoryData<string, string, string> DisallowedCases() => new()
    {
        {
            "empty bare catch",
            """
            try { Risky(); }
            catch { }
            return null;
            """,
            "an exception"
        },
        {
            "empty typed catch without variable",
            """
            try { Risky(); }
            catch (IOException) { }
            return null;
            """,
            "IOException"
        },
        {
            "empty typed catch with unused variable",
            """
            try { Risky(); }
            catch (IOException ex) { }
            return null;
            """,
            "IOException"
        },
        {
            "swallow and return null",
            """
            try { Risky(); }
            catch (InvalidOperationException) { return null; }
            return null;
            """,
            "InvalidOperationException"
        },
        {
            "swallow and return default",
            """
            try { Risky(); }
            catch (JsonException) { return default; }
            return null;
            """,
            "JsonException"
        },
        {
            "swallow and return false",
            """
            try { Risky(); }
            catch (FormatException) { return false; }
            return null;
            """,
            "FormatException"
        },
        {
            "swallow and return empty string literal",
            """
            try { Risky(); }
            catch (FormatException) { return ""; }
            return null;
            """,
            "FormatException"
        },
        {
            "swallow and return string.Empty",
            """
            try { Risky(); }
            catch (FormatException) { return string.Empty; }
            return null;
            """,
            "FormatException"
        },
        {
            "swallow and return empty collection expression",
            """
            try { Risky(); }
            catch (FormatException) { return (int[])[]; }
            return null;
            """,
            "FormatException"
        },
        {
            "bare catch returning zero",
            """
            try { Risky(); }
            catch { return 0; }
            return null;
            """,
            "an exception"
        },
        {
            "variable referenced only in when filter returning null",
            """
            try { Risky(); }
            catch (Exception e) when (e is IOException) { return null; }
            return null;
            """,
            "Exception"
        },
        {
            "variable referenced only in when filter returning false",
            """
            try { Risky(); }
            catch (Exception e) when (e is IOException) { return false; }
            return null;
            """,
            "Exception"
        },
        {
            "discard-only assignment does not observe exception",
            """
            try { Risky(); }
            catch (IOException ex) { _ = ex; return null; }
            return null;
            """,
            "IOException"
        },
        {
            "nameof only does not observe exception",
            """
            try { Risky(); }
            catch (IOException ex) { _ = nameof(ex); return null; }
            return null;
            """,
            "IOException"
        },
        {
            "named argument matching variable name does not observe exception",
            """
            try { Risky(); }
            catch (IOException ex) { NamedArg(ex: 1); return null; }
            return null;
            """,
            "IOException"
        },
        {
            "throw inside nested lambda does not count as rethrowing outer catch",
            """
            try { Risky(); }
            catch (IOException)
            {
                Action deferred = () => throw new InvalidOperationException("later");
                Enqueue(deferred);
                return null;
            }
            return null;
            """,
            "IOException"
        },
        {
            "throw inside nested catch does not count as rethrowing outer catch",
            """
            try { Risky(); }
            catch (IOException)
            {
                try { Cleanup(); }
                catch (InvalidOperationException) { throw; }
                return null;
            }
            return null;
            """,
            "IOException"
        },
        {
            "non-empty side effect without observing exception or rethrowing",
            """
            try { Risky(); }
            catch (IOException) { Cleanup(); }
            return null;
            """,
            "IOException"
        },
    };

    private static string WrapInHarness(string methodBody) => $$"""
        using System;
        using System.IO;
        using System.Text.Json;

        #nullable enable

        public sealed record StepResult(bool Succeeded, string Error);

        public static class Harness
        {
            public static object? Run()
            {
        {{methodBody}}
            }

            private static void Risky() { }
            private static void Cleanup() { }
            private static void Log(object value) { _ = value; }
            private static void Enqueue(Action action) { _ = action; }
            private static void NamedArg(int ex) { _ = ex; }
        }
        """;

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Preview));

        var compilation = CSharpCompilation.Create(
            assemblyName: "SilentCatchTests",
            syntaxTrees: [syntaxTree],
            references: BaseReferences,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilerErrors = compilation
            .GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();

        Assert.True(
            compilerErrors.Length == 0,
            $"Test snippet failed to compile:{Environment.NewLine}{string.Join(Environment.NewLine, compilerErrors.Select(static d => d.ToString()))}");

        var withAnalyzers = compilation.WithAnalyzers([new SilentCatchAnalyzer()]);
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);

        return [.. diagnostics.Where(static d => d.Id == SilentCatchAnalyzer.DiagnosticId)];
    }

    private static ImmutableArray<MetadataReference> BuildMetadataReferences()
    {
        var assemblies = new[]
        {
            typeof(object).Assembly,
            typeof(Console).Assembly,
            typeof(IOException).Assembly,
            typeof(JsonException).Assembly,
            typeof(Enumerable).Assembly,
        };

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblies)
        {
            if (!string.IsNullOrEmpty(assembly.Location))
            {
                _ = paths.Add(assembly.Location);
            }
        }

        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (runtimeDir is not null)
        {
            foreach (var name in new[] { "System.Runtime.dll", "System.Collections.dll", "netstandard.dll" })
            {
                var candidate = Path.Join(runtimeDir, name);
                if (File.Exists(candidate))
                {
                    _ = paths.Add(candidate);
                }
            }
        }

        return [.. paths.Select(static path => MetadataReference.CreateFromFile(path))];
    }
}
