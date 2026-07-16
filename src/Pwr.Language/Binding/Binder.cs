using Pwr.Language.Diagnostics;
using Pwr.Language.Runtime;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Binding;

internal sealed class Binder
{
    private readonly DiagnosticBag _diagnostics = new();
    private readonly Dictionary<string, VariableSymbol> _variables = new(StringComparer.OrdinalIgnoreCase);

    public Binder(EvaluationSession session)
    {
        foreach (var variable in session.Variables)
        {
            _variables.Add(variable.Key, new VariableSymbol(variable.Key, variable.Value.Type, variable.Value.IsExplicitlyTyped));
        }
    }

    public BoundProgram Bind(IReadOnlyList<StatementSyntax> statements)
    {
        var boundStatements = new List<BoundStatement>(statements.Count);
        foreach (var statement in statements)
        {
            boundStatements.Add(BindStatement(statement));
        }

        return new BoundProgram(boundStatements, [.. _diagnostics]);
    }

    private BoundStatement BindStatement(StatementSyntax syntax) => syntax switch
    {
        LetStatementSyntax let => BindLetStatement(let),
        AssignmentStatementSyntax assignment => BindAssignmentStatement(assignment),
        ExpressionStatementSyntax expression => new BoundExpressionStatement(BindExpression(expression.Expression)),
        _ => throw new InvalidOperationException($"Unexpected statement syntax {syntax.Kind}."),
    };

    private BoundVariableDeclaration BindLetStatement(LetStatementSyntax syntax)
    {
        var name = syntax.Variable.Text;
        var declaredType = TypeSymbol.Lookup(syntax.Type.Text);
        if (declaredType is null)
        {
            _diagnostics.Report(syntax.Type.Span, $"Unknown type '{syntax.Type.Text}'.");
            declaredType = TypeSymbol.Error;
        }

        var initializer = BindExpression(syntax.Initializer);
        if (!CanAssign(declaredType, initializer.Type))
        {
            _diagnostics.Report(
                syntax.Initializer.Span,
                $"Cannot assign a value of type '{initializer.Type.Name}' to '{declaredType.Name}'.");
        }

        var variable = new VariableSymbol(name, declaredType, IsExplicitlyTyped: true);
        if (!_variables.TryAdd(name, variable))
        {
            _diagnostics.Report(syntax.Variable.Span, $"Variable '{name}' is already declared.");
            variable = _variables[name];
        }

        return new BoundVariableDeclaration(variable, initializer);
    }

    private BoundAssignmentStatement BindAssignmentStatement(AssignmentStatementSyntax syntax)
    {
        var name = syntax.Variable.Text;
        var expression = BindExpression(syntax.Expression);
        if (!_variables.TryGetValue(name, out var variable))
        {
            variable = new VariableSymbol(name, TypeSymbol.Any, IsExplicitlyTyped: false);
            _variables.Add(name, variable);
        }
        else if (!CanAssign(variable.Type, expression.Type))
        {
            _diagnostics.Report(
                syntax.Expression.Span,
                $"Cannot assign a value of type '{expression.Type.Name}' to '{variable.Type.Name}'.");
        }

        return new BoundAssignmentStatement(variable, expression);
    }

    private BoundExpression BindExpression(ExpressionSyntax syntax) => syntax switch
    {
        LiteralExpressionSyntax literal => BindLiteralExpression(literal),
        VariableExpressionSyntax variable => BindVariableExpression(variable),
        NameExpressionSyntax name => BindNameExpression(name),
        ParenthesizedExpressionSyntax parenthesized => BindExpression(parenthesized.Expression),
        UnaryExpressionSyntax unary => BindUnaryExpression(unary),
        BinaryExpressionSyntax binary => BindBinaryExpression(binary),
        CommandExpressionSyntax command => BindCommandExpression(command),
        MemberAccessExpressionSyntax member => BindMemberAccessExpression(member),
        ArrayExpressionSyntax array => BindArrayExpression(array),
        HashtableExpressionSyntax hashtable => BindHashtableExpression(hashtable),
        _ => throw new InvalidOperationException($"Unexpected expression syntax {syntax.Kind}."),
    };

    private BoundLiteralExpression BindArrayExpression(ArrayExpressionSyntax syntax)
    {
        foreach (var element in syntax.Elements)
        {
            _ = BindExpression(element);
        }

        return new BoundLiteralExpression(null, TypeSymbol.Any);
    }

    private BoundLiteralExpression BindHashtableExpression(HashtableExpressionSyntax syntax)
    {
        foreach (var entry in syntax.Entries)
        {
            _ = BindExpression(entry.Value);
        }

        return new BoundLiteralExpression(null, TypeSymbol.Any);
    }

    private static BoundLiteralExpression BindLiteralExpression(LiteralExpressionSyntax syntax)
    {
        var type = syntax.Value switch
        {
            bool => TypeSymbol.Bool,
            long => TypeSymbol.Int,
            string => TypeSymbol.String,
            null => TypeSymbol.Null,
            _ => TypeSymbol.Any,
        };
        return new BoundLiteralExpression(syntax.Value, type);
    }

    private BoundExpression BindVariableExpression(VariableExpressionSyntax syntax)
    {
        var name = syntax.Variable.Text;
        if (_variables.TryGetValue(name, out var variable))
        {
            return new BoundVariableExpression(variable);
        }

        _diagnostics.Report(syntax.Variable.Span, $"Variable '{name}' does not exist.");
        return new BoundLiteralExpression(null, TypeSymbol.Error);
    }

    private BoundLiteralExpression BindNameExpression(NameExpressionSyntax syntax)
    {
        _diagnostics.Report(
            syntax.Identifier.Span,
            $"Command and bare-name binding is not implemented yet ('{syntax.Identifier.Text}').");
        return new BoundLiteralExpression(null, TypeSymbol.Error);
    }

    private BoundUnaryExpression BindUnaryExpression(UnaryExpressionSyntax syntax)
    {
        var operand = BindExpression(syntax.Operand);
        if (operand.Type == TypeSymbol.Int &&
            syntax.OperatorToken.Kind is SyntaxKind.PlusToken or SyntaxKind.MinusToken)
        {
            return new BoundUnaryExpression(syntax.OperatorToken.Kind, operand, TypeSymbol.Int);
        }

        _diagnostics.Report(
            syntax.OperatorToken.Span,
            $"Operator '{syntax.OperatorToken.Text}' is not defined for type '{operand.Type.Name}'.");
        return new BoundUnaryExpression(syntax.OperatorToken.Kind, operand, TypeSymbol.Error);
    }

    private BoundBinaryExpression BindBinaryExpression(BinaryExpressionSyntax syntax)
    {
        var left = BindExpression(syntax.Left);
        var right = BindExpression(syntax.Right);
        TypeSymbol? resultType = null;

        if (left.Type == TypeSymbol.Int && right.Type == TypeSymbol.Int)
        {
            resultType = TypeSymbol.Int;
        }
        else if (left.Type == TypeSymbol.String && right.Type == TypeSymbol.String &&
                 syntax.OperatorToken.Kind == SyntaxKind.PlusToken)
        {
            resultType = TypeSymbol.String;
        }

        if (resultType is null)
        {
            _diagnostics.Report(
                syntax.OperatorToken.Span,
                $"Operator '{syntax.OperatorToken.Text}' is not defined for '{left.Type.Name}' and '{right.Type.Name}'.");
            resultType = TypeSymbol.Error;
        }

        return new BoundBinaryExpression(left, syntax.OperatorToken.Kind, right, resultType);
    }

    private BoundLiteralExpression BindCommandExpression(CommandExpressionSyntax syntax)
    {
        foreach (var argument in syntax.Arguments)
        {
            _ = BindExpression(argument);
        }

        _diagnostics.Report(
            syntax.Command.Span,
            $"Command execution is not implemented yet ('{syntax.Command.Text}').");
        return new BoundLiteralExpression(null, TypeSymbol.Error);
    }

    private BoundLiteralExpression BindMemberAccessExpression(MemberAccessExpressionSyntax syntax)
    {
        _ = BindExpression(syntax.Expression);
        _diagnostics.Report(
            syntax.Member.Span,
            $"Member access is not implemented yet ('.{syntax.Member.Text}').");
        return new BoundLiteralExpression(null, TypeSymbol.Error);
    }

    private static bool CanAssign(TypeSymbol target, TypeSymbol source) =>
        target == TypeSymbol.Any || target == TypeSymbol.Error || source == TypeSymbol.Error ||
        target == source || (source == TypeSymbol.Null && !target.ClrType.IsValueType);
}
