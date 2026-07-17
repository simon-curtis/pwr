using Pwr.Language.Diagnostics;
using Pwr.Language.Runtime;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Binding;

/// <summary>Transforms recoverable syntax and resolved semantics into bound nodes.</summary>
internal sealed class Binder(SemanticModel semanticModel, EvaluationSession? session = null)
{
    private readonly DiagnosticBag _diagnostics = new();
    private readonly Dictionary<string, SemanticSymbol> _sessionVariables = CreateSessionVariables(session);

    public BoundProgram Bind(IReadOnlyList<StatementSyntax> statements) =>
        new(statements.Select(BindStatement).ToArray(), [.. _diagnostics]);

    private BoundStatement BindStatement(StatementSyntax syntax) => syntax switch
    {
        LetStatementSyntax declaration => new BoundVariableDeclaration(
            GetSymbol(declaration, declaration.Variable, SemanticSymbolKind.Variable),
            BindExpression(declaration.Initializer)),
        AssignmentStatementSyntax assignment => new BoundAssignmentStatement(
            GetSymbol(assignment, assignment.Variable, SemanticSymbolKind.Variable),
            BindExpression(assignment.Expression)),
        ExpressionStatementSyntax expression => new BoundExpressionStatement(BindExpression(expression.Expression)),
        FunctionDeclarationSyntax function => BindFunction(function),
        ReturnStatementSyntax returnStatement => new BoundReturnStatement(
            returnStatement.Expression is null ? null : BindExpression(returnStatement.Expression)),
        IfStatementSyntax ifStatement => new BoundIfStatement(
            ifStatement.Clauses.Select(clause => new BoundConditionalClause(
                BindExpression(clause.Condition), BindBlock(clause.Body))).ToArray(),
            ifStatement.ElseClause is null ? null : BindBlock(ifStatement.ElseClause.Body)),
        WhileStatementSyntax whileStatement => new BoundWhileStatement(
            BindExpression(whileStatement.Condition), BindBlock(whileStatement.Body)),
        ForEachStatementSyntax forEach => new BoundForEachStatement(
            GetSymbol(forEach.Variable, SemanticSymbolKind.Variable),
            BindExpression(forEach.Collection),
            BindBlock(forEach.Body)),
        BreakStatementSyntax => new BoundBreakStatement(),
        ContinueStatementSyntax => new BoundContinueStatement(),
        ParamBlockSyntax => new BoundBlockStatement([]),
        GenericStatementSyntax or CompoundStatementSyntax => new BoundErrorStatement(),
        _ => new BoundErrorStatement(),
    };

    private BoundFunctionDeclaration BindFunction(FunctionDeclarationSyntax syntax)
    {
        var function = GetSymbol(syntax, syntax.Name, SemanticSymbolKind.Function);
        var parameters = syntax.Parameters
            .Select(parameter => GetSymbol(parameter, parameter.Variable, SemanticSymbolKind.Parameter))
            .ToArray();
        return new BoundFunctionDeclaration(function, parameters, BindBlock(syntax.Body));
    }

    private BoundBlockStatement BindBlock(BlockStatementSyntax syntax) =>
        new(syntax.Statements.Select(BindStatement).ToArray());

    private BoundExpression BindExpression(ExpressionSyntax syntax) => syntax switch
    {
        MissingExpressionSyntax => new BoundErrorExpression(),
        LiteralExpressionSyntax literal => new BoundLiteralExpression(literal.Value, GetType(syntax)),
        VariableExpressionSyntax variable => BindVariable(variable),
        NameExpressionSyntax name => BindName(name),
        ParenthesizedExpressionSyntax parenthesized => BindExpression(parenthesized.Expression),
        UnaryExpressionSyntax unary => new BoundUnaryExpression(
            unary.OperatorToken.Kind, BindExpression(unary.Operand), GetType(syntax)),
        BinaryExpressionSyntax binary => new BoundBinaryExpression(
            BindExpression(binary.Left), binary.OperatorToken.Kind, BindExpression(binary.Right), GetType(syntax)),
        CommandExpressionSyntax command => BindCall(command),
        MemberAccessExpressionSyntax member => new BoundMemberAccessExpression(
            BindExpression(member.Expression),
            semanticModel.GetSymbolInfo(member).Symbol ?? semanticModel.GetSymbolInfo(member.Member).Symbol,
            member.Member.Text,
            GetType(member)),
        ArrayExpressionSyntax array => new BoundArrayExpression(
            array.Elements.Select(BindExpression).ToArray(), GetType(array)),
        HashtableExpressionSyntax hashtable => new BoundHashtableExpression(
            hashtable.Entries.Select(entry => new BoundHashtableEntry(entry.Key.Text, BindExpression(entry.Value))).ToArray(),
            GetType(hashtable)),
        _ => new BoundErrorExpression(),
    };

    private BoundExpression BindVariable(VariableExpressionSyntax syntax)
    {
        var symbol = semanticModel.GetSymbolInfo(syntax).Symbol ??
            semanticModel.GetSymbolInfo(syntax.Variable).Symbol;
        if (symbol is null && _sessionVariables.TryGetValue(syntax.Variable.Text, out var sessionSymbol))
        {
            symbol = sessionSymbol;
        }

        return symbol is null ? new BoundErrorExpression() : new BoundVariableExpression(symbol, GetType(syntax));
    }

    private BoundExpression BindName(NameExpressionSyntax syntax)
    {
        var symbol = semanticModel.GetSymbolInfo(syntax).Symbol ?? semanticModel.GetSymbolInfo(syntax.Identifier).Symbol;
        if (symbol is not null)
        {
            return new BoundCallExpression(symbol, syntax.Identifier.Text, [], GetType(syntax));
        }

        _diagnostics.Report(syntax.Identifier.Span,
            $"Command and bare-name binding is not implemented yet ('{syntax.Identifier.Text}').");
        return new BoundErrorExpression();
    }

    private BoundExpression BindCall(CommandExpressionSyntax syntax)
    {
        var symbol = semanticModel.GetSymbolInfo(syntax).Symbol ?? semanticModel.GetSymbolInfo(syntax.Command).Symbol;
        var arguments = syntax.Arguments.Select(BindExpression).ToArray();
        if (symbol is null)
        {
            _diagnostics.Report(syntax.Command.Span,
                $"Command execution is not implemented yet ('{syntax.Command.Text}').");
            return new BoundErrorExpression();
        }

        return new BoundCallExpression(
            symbol,
            syntax.Command.Text,
            arguments,
            GetType(syntax));
    }

    private TypeSymbol GetType(SyntaxNode syntax) => semanticModel.GetTypeInfo(syntax).Type;

    private SemanticSymbol GetSymbol(SyntaxNode node, SyntaxToken token, SemanticSymbolKind fallbackKind) =>
        semanticModel.GetDeclaredSymbol(node) ?? semanticModel.GetSymbolInfo(node).Symbol ??
        semanticModel.GetSymbolInfo(token).Symbol ?? GetSymbol(token, fallbackKind);

    private SemanticSymbol GetSymbol(SyntaxToken token, SemanticSymbolKind fallbackKind)
    {
        if (_sessionVariables.TryGetValue(token.Text, out var existing))
        {
            return existing;
        }

        return new SemanticSymbol(token.Text, fallbackKind, GetType(token), token.Span);
    }

    private static Dictionary<string, SemanticSymbol> CreateSessionVariables(EvaluationSession? session) =>
        session?.Variables.ToDictionary(
            pair => pair.Key,
            pair => new SemanticSymbol(pair.Key, SemanticSymbolKind.Variable, pair.Value.Type),
            StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, SemanticSymbol>(StringComparer.OrdinalIgnoreCase);
}
