using Pwr.Language.Binding;
using Pwr.Language.Syntax;

namespace Pwr.Language.Runtime;

internal sealed class Interpreter(BoundProgram program, EvaluationSession session)
{
    private readonly Dictionary<string, BoundFunctionDeclaration> _functions =
        program.Statements.OfType<BoundFunctionDeclaration>().ToDictionary(
            function => function.Function.Name,
            StringComparer.OrdinalIgnoreCase);

    public object? Evaluate()
    {
        try
        {
            return EvaluateStatements(program.Statements);
        }
        catch (ReturnSignal signal)
        {
            return signal.Value;
        }
    }

    private object? EvaluateStatement(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundErrorStatement:
                return null;
            case BoundBlockStatement block:
                return EvaluateStatements(block.Statements);
            case BoundVariableDeclaration declaration:
                var initialValue = EvaluateExpression(declaration.Initializer);
                session.Variables[declaration.Variable.Name] = new(
                    declaration.Variable.Type,
                    true,
                    initialValue);
                return null;
            case BoundAssignmentStatement assignment:
                var assignedValue = EvaluateExpression(assignment.Expression);
                session.Variables[assignment.Variable.Name] = new(
                    assignment.Variable.Type,
                    session.Variables.TryGetValue(assignment.Variable.Name, out var existing) &&
                        existing.IsExplicitlyTyped,
                    assignedValue);
                return null;
            case BoundExpressionStatement expression:
                return EvaluateExpression(expression.Expression);
            case BoundIfStatement conditional:
                foreach (var clause in conditional.Clauses)
                {
                    if (IsTrue(EvaluateExpression(clause.Condition)))
                    {
                        return EvaluateStatement(clause.Body);
                    }
                }
                return conditional.ElseBody is null ? null : EvaluateStatement(conditional.ElseBody);
            case BoundWhileStatement loop:
                object? loopResult = null;
                while (IsTrue(EvaluateExpression(loop.Condition)))
                {
                    try { loopResult = EvaluateStatement(loop.Body); }
                    catch (ContinueSignal) { continue; }
                    catch (BreakSignal) { break; }
                }
                return loopResult;
            case BoundForEachStatement loop:
                object? forEachResult = null;
                if (EvaluateExpression(loop.Collection) is System.Collections.IEnumerable values)
                {
                    foreach (var value in values)
                    {
                        session.Variables[loop.Variable.Name] = new(loop.Variable.Type, false, value);
                        try { forEachResult = EvaluateStatement(loop.Body); }
                        catch (ContinueSignal) { continue; }
                        catch (BreakSignal) { break; }
                    }
                }
                return forEachResult;
            case BoundBreakStatement:
                throw new BreakSignal();
            case BoundContinueStatement:
                throw new ContinueSignal();
            case BoundReturnStatement returnStatement:
                throw new ReturnSignal(returnStatement.Expression is null
                    ? null : EvaluateExpression(returnStatement.Expression));
            case BoundFunctionDeclaration:
                return null;
            default:
                throw new InvalidOperationException($"Unexpected bound statement {statement.Kind}.");
        }
    }

    private object? EvaluateExpression(BoundExpression expression) => expression switch
    {
        BoundErrorExpression => null,
        BoundLiteralExpression literal => literal.Value,
        BoundVariableExpression variable => session.Variables[variable.Variable.Name].Value,
        BoundUnaryExpression unary => EvaluateUnaryExpression(unary),
        BoundBinaryExpression binary => EvaluateBinaryExpression(binary),
        BoundCallExpression call => EvaluateCall(call),
        BoundArrayExpression array => array.Elements.Select(EvaluateExpression).ToArray(),
        BoundHashtableExpression hashtable => EvaluateHashtable(hashtable),
        BoundMemberAccessExpression member => EvaluateMemberAccess(member),
        _ => throw new InvalidOperationException($"Unexpected bound expression {expression.Kind}."),
    };

    private object? EvaluateCall(BoundCallExpression expression)
    {
        if (!_functions.TryGetValue(expression.Name, out var function))
        {
            return null;
        }

        var arguments = expression.Arguments.Select(EvaluateExpression).ToArray();
        var saved = new Dictionary<string, VariableState?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < function.Parameters.Count; index++)
        {
            var parameter = function.Parameters[index];
            saved[parameter.Name] = session.Variables.GetValueOrDefault(parameter.Name);
            session.Variables[parameter.Name] = new(
                parameter.Type,
                parameter.Type != Semantics.TypeSymbol.Any,
                index < arguments.Length ? arguments[index] : null);
        }

        try
        {
            return EvaluateStatement(function.Body);
        }
        catch (ReturnSignal signal)
        {
            return signal.Value;
        }
        finally
        {
            foreach (var (name, value) in saved)
            {
                if (value is null)
                {
                    session.Variables.Remove(name);
                }
                else
                {
                    session.Variables[name] = value;
                }
            }
        }
    }

    private object? EvaluateStatements(IReadOnlyList<BoundStatement> statements)
    {
        object? result = null;
        foreach (var statement in statements)
        {
            var statementResult = EvaluateStatement(statement);
            if (statement is not (BoundVariableDeclaration or BoundAssignmentStatement or
                BoundFunctionDeclaration or BoundBreakStatement or BoundContinueStatement))
            {
                result = statementResult;
            }
        }
        return result;
    }

    private System.Collections.Hashtable EvaluateHashtable(BoundHashtableExpression expression)
    {
        var result = new System.Collections.Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in expression.Entries)
        {
            result[entry.Key] = EvaluateExpression(entry.Value);
        }
        return result;
    }

    private object? EvaluateMemberAccess(BoundMemberAccessExpression expression)
    {
        var receiver = EvaluateExpression(expression.Receiver);
        return receiver?.GetType().GetProperty(
            expression.Name,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.IgnoreCase)?.GetValue(receiver);
    }

    private static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool boolean => boolean,
        string text => text.Length != 0,
        _ => true,
    };

    private sealed class BreakSignal : Exception;
    private sealed class ContinueSignal : Exception;
    private sealed class ReturnSignal(object? value) : Exception
    {
        public object? Value { get; } = value;
    }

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
