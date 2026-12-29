using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Foundations.Analyzers;

/// <summary>
/// Reports catch blocks that swallow exceptions without rethrowing or observing the caught exception.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SilentCatchAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Diagnostic identifier for silent catch blocks.</summary>
    public const string DiagnosticId = "FND001";

    private const string Category = "Reliability";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Do not swallow exceptions silently",
        messageFormat: "Catch block swallows {0} without rethrowing or observing the exception",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Let the exception propagate, wrap and rethrow it, return a typed error carrying the failure, or log/record the exception before handling it. For rare best-effort cleanup, suppress locally with #pragma warning disable FND001 and a reason.");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeCatchClause, OperationKind.CatchClause);
    }

    private static void AnalyzeCatchClause(OperationAnalysisContext context)
    {
        if (context.Operation is not ICatchClauseOperation catchOperation
            || catchOperation.Syntax is not CatchClauseSyntax catchSyntax
            || catchOperation.Handler is not IBlockOperation handler)
        {
            return;
        }

        if (ContainsDirectThrow(handler))
        {
            return;
        }

        if (catchOperation.ExceptionDeclarationOrExpression is IVariableDeclaratorOperation declarator
            && ObservesException(handler, declarator.Symbol))
        {
            return;
        }

        var caughtTypeName = GetCaughtTypeName(catchOperation, catchSyntax);
        context.ReportDiagnostic(Diagnostic.Create(Rule, catchSyntax.CatchKeyword.GetLocation(), caughtTypeName));
    }

    private static bool ContainsDirectThrow(IOperation root)
    {
        var stack = new Stack<IOperation>();
        PushChildren(stack, root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            switch (current)
            {
                case IThrowOperation:
                    return true;
                case IAnonymousFunctionOperation:
                case ILocalFunctionOperation:
                case ICatchClauseOperation:
                    continue;
                default:
                    PushChildren(stack, current);
                    break;
            }
        }

        return false;
    }

    private static bool ObservesException(IBlockOperation handler, ILocalSymbol exceptionSymbol)
    {
        var stack = new Stack<IOperation>();
        PushChildren(stack, handler);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current is ILocalReferenceOperation localRef
                && SymbolEqualityComparer.Default.Equals(localRef.Local, exceptionSymbol)
                && !IsNonObservingReference(localRef))
            {
                return true;
            }

            PushChildren(stack, current);
        }

        return false;
    }

    private static bool IsNonObservingReference(ILocalReferenceOperation localRef)
    {
        IOperation node = localRef;
        while (node.Parent is IConversionOperation { IsImplicit: true } conversion)
        {
            node = conversion;
        }

        if (node.Parent is INameOfOperation)
        {
            return true;
        }

        if (node.Parent is ISimpleAssignmentOperation assignment)
        {
            if (ReferenceEquals(assignment.Target, node))
            {
                return true;
            }

            if (assignment.Target is IDiscardOperation && ReferenceEquals(assignment.Value, node))
            {
                return true;
            }
        }

        return false;
    }

    private static void PushChildren(Stack<IOperation> stack, IOperation parent)
    {
        foreach (var child in parent.ChildOperations)
        {
            stack.Push(child);
        }
    }

    private static string GetCaughtTypeName(ICatchClauseOperation catchOperation, CatchClauseSyntax catchSyntax)
    {
        if (catchSyntax.Declaration is null)
        {
            return "an exception";
        }

        if (catchOperation.ExceptionType is { TypeKind: not TypeKind.Error } exceptionType)
        {
            return exceptionType.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
        }

        return catchSyntax.Declaration.Type.ToString();
    }
}
