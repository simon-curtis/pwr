using Pwr.Language.Binding;
using Pwr.Language.Syntax;

namespace Pwr.Language.Runtime;

internal sealed class Interpreter(BoundProgram program, EvaluationSession session)
{
    public object? Evaluate()
    {
        object? result = null;
        foreach (var statement in program.Statements)
        {
            result = EvaluateStatement(statement);
        }

        return result;
    }

    private object? EvaluateStatement(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundVariableDeclaration declaration:
                var initialValue = EvaluateExpression(declaration.Initializer);
                session.Variables[declaration.Variable.Name] = new(
                    declaration.Variable.Type,
                    declaration.Variable.IsExplicitlyTyped,
                    initialValue);
                return null;
            case BoundAssignmentStatement assignment:
                var assignedValue = EvaluateExpression(assignment.Expression);
                session.Variables[assignment.Variable.Name] = new(
                    assignment.Variable.Type,
                    assignment.Variable.IsExplicitlyTyped,
                    assignedValue);
                return null;
            case BoundExpressionStatement expression:
                return EvaluateExpression(expression.Expression);
            default:
                throw new InvalidOperationException($"Unexpected bound statement {statement.Kind}.");
        }
    }

    private object? EvaluateExpression(BoundExpression expression) => expression switch
    {
        BoundLiteralExpression literal => literal.Value,
        BoundVariableExpression variable => session.Variables[variable.Variable.Name].Value,
        BoundUnaryExpression unary => EvaluateUnaryExpression(unary),
        BoundBinaryExpression binary => EvaluateBinaryExpression(binary),
        _ => throw new InvalidOperationException($"Unexpected bound expression {expression.Kind}."),
    };

    private long EvaluateUnaryExpression(BoundUnaryExpression expression)
    {
        var operand = (long)EvaluateExpression(expression.Operand)!;
        return expression.OperatorKind switch
        {
            SyntaxKind.PlusToken => operand,
            SyntaxKind.MinusToken => checked(-operand),
            _ => throw new InvalidOperationException($"Unexpected unary operator {expression.OperatorKind}."),
        };
    }

    private object EvaluateBinaryExpression(BoundBinaryExpression expression)
    {
        var left = EvaluateExpression(expression.Left);
        var right = EvaluateExpression(expression.Right);

        if (left is string leftString && right is string rightString)
        {
            return string.Concat(leftString, rightString);
        }

        var leftInteger = (long)left!;
        var rightInteger = (long)right!;
        return expression.OperatorKind switch
        {
            SyntaxKind.PlusToken => checked(leftInteger + rightInteger),
            SyntaxKind.MinusToken => checked(leftInteger - rightInteger),
            SyntaxKind.StarToken => checked(leftInteger * rightInteger),
            SyntaxKind.SlashToken => leftInteger / rightInteger,
            _ => throw new InvalidOperationException($"Unexpected binary operator {expression.OperatorKind}."),
        };
    }
}
