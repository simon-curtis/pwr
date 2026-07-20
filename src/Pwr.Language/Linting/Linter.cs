using Pwr.Language.Semantics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Lexing;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Linting;

/// <summary>Runs the complete set of compiler-owned, execution-free lint rules.</summary>
public static class Linter
{
    private static readonly HashSet<string> PreferenceVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "$ConfirmPreference",
        "$DebugPreference",
        "$ErrorActionPreference",
        "$ErrorView",
        "$FormatEnumerationLimit",
        "$InformationPreference",
        "$MaximumHistoryCount",
        "$OutputEncoding",
        "$ProgressPreference",
        "$PSDefaultParameterValues",
        "$PSEmailServer",
        "$PSModuleAutoLoadingPreference",
        "$PSSessionApplicationName",
        "$PSSessionConfigurationName",
        "$PSSessionOption",
        "$VerbosePreference",
        "$WarningPreference",
        "$WhatIfPreference",
    };

    public static IReadOnlyList<LintDiagnostic> Analyze(Compilation compilation) =>
        Analyze(compilation, compilation.GetSemanticModel());

    public static IReadOnlyList<LintDiagnostic> Analyze(
        Compilation compilation,
        SemanticModel semanticModel)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(semanticModel);

        var diagnostics = new List<LintDiagnostic>();
        AddUnusedSymbolDiagnostics(compilation, semanticModel, diagnostics);
        var analyzer = new SyntaxAnalyzer(diagnostics);
        analyzer.Analyze(compilation.SyntaxTree.Root.Statements);
        return diagnostics
            .OrderBy(diagnostic => diagnostic.Span.Start)
            .ThenBy(diagnostic => diagnostic.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AddUnusedSymbolDiagnostics(
        Compilation compilation,
        SemanticModel semanticModel,
        List<LintDiagnostic> diagnostics)
    {
        var lexicalReads = GetLexicalReads(compilation, semanticModel);
        foreach (var group in semanticModel.Occurrences
            .Where(occurrence => occurrence.Symbol.DeclarationSpan is not null &&
                occurrence.Symbol.Kind is SemanticSymbolKind.Variable or SemanticSymbolKind.Parameter)
            .GroupBy(occurrence => (
                occurrence.Symbol.Kind,
                Declaration: occurrence.Symbol.DeclarationSpan!.Value)))
        {
            var declaration = group.FirstOrDefault(occurrence =>
                occurrence.Role == SemanticOccurrenceRole.Declaration);
            if (declaration is null || PreferenceVariables.Contains(declaration.Symbol.Name) ||
                lexicalReads.Contains(declaration.Symbol.Name) ||
                group.Any(occurrence => occurrence.Role is
                    SemanticOccurrenceRole.Read or SemanticOccurrenceRole.Argument))
            {
                continue;
            }

            var symbol = declaration.Symbol;
            var isParameter = group.Key.Kind == SemanticSymbolKind.Parameter;
            diagnostics.Add(new LintDiagnostic(
                isParameter ? "PWR2002" : "PWR2001",
                LintSeverity.Warning,
                declaration.Span,
                isParameter
                    ? $"Parameter '{symbol.Name}' is never used."
                    : $"Variable '{symbol.Name}' is assigned but never used."));
        }
    }

    private static HashSet<string> GetLexicalReads(
        Compilation compilation,
        SemanticModel semanticModel)
    {
        var nonReadSpans = semanticModel.Occurrences
            .Where(occurrence => occurrence.Role is
                SemanticOccurrenceRole.Declaration or SemanticOccurrenceRole.Write)
            .Select(occurrence => occurrence.Span)
            .ToHashSet();
        var reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var source = compilation.SyntaxTree.Text;
        var lexer = new Lexer(source, compilation.Options);
        LexedToken? pendingVariable = null;
        while (true)
        {
            var token = lexer.Lex();
            if (pendingVariable is { } variable)
            {
                if (!IsAssignmentOperator(token.Kind))
                {
                    reads.Add(source.GetText(variable.Span));
                }
                pendingVariable = null;
            }

            if (token.Kind == SyntaxKind.VariableToken && !nonReadSpans.Contains(token.Span))
            {
                pendingVariable = token;
            }
            else if (token.Kind == SyntaxKind.StringToken)
            {
                AddExpandableStringReads(source.GetText(token.Span), reads);
            }

            if (token.Kind == SyntaxKind.EndOfFileToken)
            {
                break;
            }
        }

        return reads;
    }

    private static bool IsAssignmentOperator(SyntaxKind kind) => kind is
        SyntaxKind.EqualsToken or SyntaxKind.PlusEqualsToken or SyntaxKind.MinusEqualsToken or
        SyntaxKind.StarEqualsToken or SyntaxKind.SlashEqualsToken;

    private static void AddExpandableStringReads(string text, HashSet<string> reads)
    {
        if (text.Length < 3 || text[0] != '"')
        {
            return;
        }

        for (var index = 1; index < text.Length - 1; index++)
        {
            if (text[index] != '$')
            {
                continue;
            }

            var escapeCount = 0;
            for (var before = index - 1; before >= 0 && text[before] == '`'; before--)
            {
                escapeCount++;
            }
            if (escapeCount % 2 != 0)
            {
                continue;
            }

            if (index + 2 < text.Length && text[index + 1] == '{')
            {
                var close = text.IndexOf('}', index + 2);
                if (close > index + 2)
                {
                    reads.Add('$' + text[(index + 2)..close]);
                    index = close;
                }
                continue;
            }

            var end = index + 1;
            while (end < text.Length - 1 &&
                (char.IsLetterOrDigit(text[end]) || text[end] is '_' or ':' or '?'))
            {
                end++;
            }
            if (end > index + 1)
            {
                reads.Add(text[index..end]);
                index = end - 1;
            }
        }
    }

    private sealed class SyntaxAnalyzer(List<LintDiagnostic> diagnostics)
    {
        private readonly List<LabelTarget> _labels = [];

        public void Analyze(IReadOnlyList<StatementSyntax> statements) => AnalyzeBlock(statements);

        private bool AnalyzeBlock(IReadOnlyList<StatementSyntax> statements)
        {
            var terminated = false;
            foreach (var statement in statements)
            {
                if (terminated)
                {
                    Report("PWR2003", statement.Span, "Unreachable statement.");
                    AnalyzeStatement(statement);
                    continue;
                }

                terminated = AnalyzeStatement(statement);
            }

            return terminated;
        }

        private bool AnalyzeStatement(StatementSyntax statement)
        {
            switch (statement)
            {
                case ReturnStatementSyntax or ThrowStatementSyntax or ExitStatementSyntax:
                    return true;
                case BreakStatementSyntax breakStatement:
                    ValidateLabel(breakStatement.Label, continueOnly: false);
                    return true;
                case ContinueStatementSyntax continueStatement:
                    ValidateLabel(continueStatement.Label, continueOnly: true);
                    return true;
                case FunctionDeclarationSyntax function:
                    AnalyzeParameters(function.Parameters.Count != 0
                        ? function.Parameters
                        : function.Body.Statements.OfType<ParamBlockSyntax>().FirstOrDefault()?.Parameters ?? []);
                    AnalyzeBlock(function.Body.Statements);
                    return false;
                case ParamBlockSyntax parameterBlock:
                    AnalyzeParameters(parameterBlock.Parameters);
                    return false;
                case AttributeStatementSyntax attribute:
                    foreach (var argument in attribute.Attribute.Arguments) AnalyzeExpression(argument);
                    return false;
                case NamedBlockStatementSyntax namedBlock:
                    AnalyzeBlock(namedBlock.Body.Statements);
                    return false;
                case TrapStatementSyntax trap:
                    AnalyzeBlock(trap.Body.Statements);
                    return false;
                case UsingStatementSyntax:
                    return false;
                case EnumDeclarationSyntax enumDeclaration:
                    foreach (var member in enumDeclaration.Members)
                        if (member.Value is not null)
                            AnalyzeExpression(member.Value);
                    return false;
                case IfStatementSyntax conditional:
                    return AnalyzeIf(conditional);
                case WhileStatementSyntax loop:
                    AnalyzeBlock(loop.Body.Statements);
                    return false;
                case ForEachStatementSyntax loop:
                    AnalyzeBlock(loop.Body.Statements);
                    return false;
                case ForStatementSyntax loop:
                    AnalyzeBlock(loop.Body.Statements);
                    return false;
                case DoStatementSyntax loop:
                    AnalyzeBlock(loop.Body.Statements);
                    return false;
                case SwitchStatementSyntax switchStatement:
                    return AnalyzeSwitch(switchStatement);
                case TryStatementSyntax tryStatement:
                    return AnalyzeTry(tryStatement);
                case LabeledStatementSyntax labeled:
                    return AnalyzeLabeled(labeled);
                default:
                    AnalyzeNestedScriptBlocks(statement);
                    return false;
            }
        }

        private void AnalyzeParameters(IReadOnlyList<ParameterSyntax> parameters)
        {
            foreach (var parameter in parameters)
            {
                foreach (var attribute in parameter.Attributes)
                    foreach (var argument in attribute.Arguments)
                        AnalyzeExpression(argument);
                if (parameter.DefaultValue is not null) AnalyzeExpression(parameter.DefaultValue);
            }
        }

        private bool AnalyzeIf(IfStatementSyntax statement)
        {
            var terminates = statement.ElseClause is not null;
            foreach (var clause in statement.Clauses)
            {
                terminates &= AnalyzeBlock(clause.Body.Statements);
                AnalyzeExpression(clause.Condition);
            }
            if (statement.ElseClause is not null)
            {
                terminates &= AnalyzeBlock(statement.ElseClause.Body.Statements);
            }
            return terminates;
        }

        private bool AnalyzeSwitch(SwitchStatementSyntax statement)
        {
            var hasDefault = false;
            var terminates = statement.Clauses.Count != 0;
            foreach (var clause in statement.Clauses)
            {
                hasDefault |= clause.DefaultKeyword is not null;
                terminates &= AnalyzeBlock(clause.Body.Statements);
            }
            AnalyzeExpression(statement.Condition);
            return hasDefault && terminates;
        }

        private bool AnalyzeTry(TryStatementSyntax statement)
        {
            var tryTerminates = AnalyzeBlock(statement.Body.Statements);
            var catchesTerminate = true;
            foreach (var clause in statement.Catches)
            {
                if (clause.Body.Statements.Count == 0)
                {
                    Report("PWR2006", clause.CatchKeyword.Span,
                        "Empty catch block silently discards an error.");
                }
                catchesTerminate &= AnalyzeBlock(clause.Body.Statements);
            }

            var finallyTerminates = statement.FinallyClause is not null &&
                AnalyzeBlock(statement.FinallyClause.Body.Statements);
            return finallyTerminates || tryTerminates && catchesTerminate;
        }

        private bool AnalyzeLabeled(LabeledStatementSyntax statement)
        {
            var isLoop = statement.Statement is WhileStatementSyntax or ForEachStatementSyntax or
                ForStatementSyntax or DoStatementSyntax;
            var isBreakTarget = isLoop || statement.Statement is SwitchStatementSyntax;
            if (!isBreakTarget)
            {
                Report("PWR2004", statement.Label.Span,
                    $"Label '{statement.Label.Text}' must target a loop or switch statement.");
            }
            if (_labels.Any(label => label.Name.Equals(statement.Label.Text,
                StringComparison.OrdinalIgnoreCase)))
            {
                Report("PWR2004", statement.Label.Span,
                    $"Label '{statement.Label.Text}' duplicates an enclosing label.");
            }

            _labels.Add(new LabelTarget(statement.Label.Text, isLoop, isBreakTarget));
            try
            {
                return AnalyzeStatement(statement.Statement);
            }
            finally
            {
                _labels.RemoveAt(_labels.Count - 1);
            }
        }

        private void ValidateLabel(SyntaxToken? label, bool continueOnly)
        {
            if (label is null)
            {
                return;
            }

            var target = _labels.LastOrDefault(candidate => candidate.Name.Equals(
                label.Text, StringComparison.OrdinalIgnoreCase));
            var isValid = target is not null &&
                (continueOnly ? target.IsLoop : target.IsBreakTarget);
            if (!isValid)
            {
                var operation = continueOnly ? "continue" : "break";
                Report("PWR2005", label.Span,
                    $"Label '{label.Text}' is not a valid target for '{operation}'.");
            }
        }

        private void AnalyzeNestedScriptBlocks(StatementSyntax statement)
        {
            switch (statement)
            {
                case ExpressionStatementSyntax expression:
                    AnalyzeExpression(expression.Expression);
                    break;
                case AssignmentStatementSyntax assignment:
                    AnalyzeExpression(assignment.Expression);
                    break;
                case LetStatementSyntax declaration:
                    AnalyzeExpression(declaration.Initializer);
                    break;
            }
        }

        private void AnalyzeExpression(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case ScriptBlockExpressionSyntax scriptBlock:
                    AnalyzeBlock(scriptBlock.Block.Statements);
                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    AnalyzeExpression(parenthesized.Expression);
                    break;
                case UnaryExpressionSyntax unary:
                    AnalyzeExpression(unary.Operand);
                    break;
                case BinaryExpressionSyntax binary:
                    AnalyzeExpression(binary.Left);
                    AnalyzeExpression(binary.Right);
                    break;
                case CommaExpressionSyntax comma:
                    foreach (var element in comma.Elements) AnalyzeExpression(element);
                    break;
                case ArrayExpressionSyntax array:
                    foreach (var item in array.Elements) AnalyzeExpression(item);
                    break;
                case HashtableExpressionSyntax hashtable:
                    foreach (var entry in hashtable.Entries) AnalyzeExpression(entry.Value);
                    break;
                case CommandExpressionSyntax command:
                    foreach (var argument in command.Arguments) AnalyzeExpression(argument);
                    break;
                case MemberAccessExpressionSyntax member:
                    AnalyzeExpression(member.Expression);
                    break;
                case CastExpressionSyntax cast:
                    AnalyzeExpression(cast.Expression);
                    break;
                case IndexExpressionSyntax index:
                    AnalyzeExpression(index.Expression);
                    AnalyzeExpression(index.Index);
                    break;
                case InvocationExpressionSyntax invocation:
                    AnalyzeExpression(invocation.Expression);
                    foreach (var argument in invocation.Arguments) AnalyzeExpression(argument);
                    break;
                case StaticMemberAccessExpressionSyntax member:
                    AnalyzeExpression(member.Expression);
                    break;
                case InvocationOperatorExpressionSyntax invocation:
                    AnalyzeExpression(invocation.Command);
                    foreach (var argument in invocation.Arguments) AnalyzeExpression(argument);
                    break;
                case AssignmentExpressionSyntax assignment:
                    AnalyzeExpression(assignment.Target);
                    AnalyzeExpression(assignment.Expression);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    AnalyzeExpression(postfix.Operand);
                    break;
                case PipelineExpressionSyntax pipeline:
                    foreach (var element in pipeline.Elements) AnalyzeExpression(element);
                    break;
            }
        }

        private void Report(string id, Text.TextSpan span, string message) =>
            diagnostics.Add(new LintDiagnostic(id, LintSeverity.Warning, span, message));

        private sealed record LabelTarget(string Name, bool IsLoop, bool IsBreakTarget);
    }
}
