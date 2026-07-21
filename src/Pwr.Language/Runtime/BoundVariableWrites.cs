using Pwr.Language.Binding;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;

namespace Pwr.Language.Runtime;

internal static class BoundVariableWrites
{
    public static IReadOnlyList<SemanticSymbol> Collect(BoundBlockStatement block)
    {
        var variables = new HashSet<SemanticSymbol>(ReferenceEqualityComparer.Instance);
        VisitStatement(block, variables);
        return variables.ToArray();
    }

    private static void VisitStatement(BoundStatement statement, HashSet<SemanticSymbol> variables)
    {
        switch (statement)
        {
            case BoundBlockStatement block:
                foreach (var child in block.Statements) VisitStatement(child, variables);
                break;
            case BoundVariableDeclaration declaration:
                variables.Add(declaration.Variable);
                VisitExpression(declaration.Initializer, variables);
                break;
            case BoundAssignmentStatement assignment:
                variables.Add(assignment.Variable);
                VisitExpression(assignment.Expression, variables);
                break;
            case BoundExpressionStatement expression:
                VisitExpression(expression.Expression, variables);
                break;
            case BoundIfStatement conditional:
                foreach (var clause in conditional.Clauses)
                {
                    VisitExpression(clause.Condition, variables);
                    VisitStatement(clause.Body, variables);
                }
                if (conditional.ElseBody is not null) VisitStatement(conditional.ElseBody, variables);
                break;
            case BoundWhileStatement loop:
                VisitExpression(loop.Condition, variables);
                VisitStatement(loop.Body, variables);
                break;
            case BoundForEachStatement loop:
                variables.Add(loop.Variable);
                VisitExpression(loop.Collection, variables);
                VisitStatement(loop.Body, variables);
                break;
            case BoundForStatement loop:
                VisitOptionalExpression(loop.Initializer, variables);
                VisitOptionalExpression(loop.Condition, variables);
                VisitOptionalExpression(loop.Iterator, variables);
                VisitStatement(loop.Body, variables);
                break;
            case BoundDoStatement loop:
                VisitStatement(loop.Body, variables);
                VisitExpression(loop.Condition, variables);
                break;
            case BoundSwitchStatement nested:
                VisitExpression(nested.Condition, variables);
                foreach (var clause in nested.Clauses)
                {
                    VisitExpression(clause.Label!, variables);
                    VisitStatement(clause.Body, variables);
                }
                if (nested.DefaultBody is not null) VisitStatement(nested.DefaultBody, variables);
                break;
            case BoundTryStatement tryStatement:
                VisitStatement(tryStatement.Body, variables);
                foreach (var clause in tryStatement.Catches) VisitStatement(clause.Body, variables);
                if (tryStatement.FinallyBody is not null) VisitStatement(tryStatement.FinallyBody, variables);
                break;
            case BoundThrowStatement throwStatement:
                VisitOptionalExpression(throwStatement.Expression, variables);
                break;
            case BoundExitStatement exitStatement:
                VisitOptionalExpression(exitStatement.Expression, variables);
                break;
            case BoundAttributeStatement attribute:
                foreach (var argument in attribute.Arguments) VisitExpression(argument, variables);
                break;
            case BoundParameterBlockStatement parameterBlock:
                foreach (var parameter in parameterBlock.Parameters) variables.Add(parameter);
                foreach (var metadata in parameterBlock.ParameterMetadata)
                    VisitOptionalExpression(metadata.DefaultValue, variables);
                break;
            case BoundNamedBlockStatement namedBlock:
                VisitStatement(namedBlock.Body, variables);
                break;
            case BoundTrapStatement trap:
                VisitStatement(trap.Body, variables);
                break;
            case BoundLabeledStatement labeled:
                VisitStatement(labeled.Statement, variables);
                break;
            case BoundReturnStatement returnStatement:
                VisitOptionalExpression(returnStatement.Expression, variables);
                break;
            case BoundEnumDeclaration declaration:
                foreach (var member in declaration.Members) VisitOptionalExpression(member.Value, variables);
                break;
            case BoundFunctionDeclaration:
            case BoundErrorStatement:
            case BoundUsingStatement:
            case BoundBreakStatement:
            case BoundContinueStatement:
                break;
        }
    }

    private static void VisitExpression(BoundExpression expression, HashSet<SemanticSymbol> variables)
    {
        switch (expression)
        {
            case BoundUnaryExpression unary:
                if (unary.OperatorKind is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken &&
                    unary.Operand is BoundVariableExpression prefixVariable)
                {
                    variables.Add(prefixVariable.Variable);
                }
                VisitExpression(unary.Operand, variables);
                break;
            case BoundBinaryExpression binary:
                VisitExpression(binary.Left, variables);
                VisitExpression(binary.Right, variables);
                break;
            case BoundCallExpression call:
                foreach (var argument in call.Arguments) VisitExpression(argument, variables);
                break;
            case BoundMemberAccessExpression member:
                VisitExpression(member.Receiver, variables);
                break;
            case BoundArrayExpression array:
                foreach (var element in array.Elements) VisitExpression(element, variables);
                break;
            case BoundHashtableExpression hashtable:
                foreach (var entry in hashtable.Entries) VisitExpression(entry.Value, variables);
                break;
            case BoundAssignmentExpression assignment:
                if (assignment.Target is BoundVariableExpression assignedVariable)
                    variables.Add(assignedVariable.Variable);
                VisitExpression(assignment.Target, variables);
                VisitExpression(assignment.Expression, variables);
                break;
            case BoundPostfixUnaryExpression postfix:
                if (postfix.Operand is BoundVariableExpression postfixVariable)
                    variables.Add(postfixVariable.Variable);
                VisitExpression(postfix.Operand, variables);
                break;
            case BoundPipelineExpression pipeline:
                foreach (var element in pipeline.Elements) VisitExpression(element, variables);
                break;
            case BoundCastExpression cast:
                VisitExpression(cast.Expression, variables);
                break;
            case BoundIndexExpression index:
                VisitExpression(index.Receiver, variables);
                VisitExpression(index.Index, variables);
                break;
            case BoundInvocationExpression invocation:
                VisitExpression(invocation.Target, variables);
                foreach (var argument in invocation.Arguments) VisitExpression(argument, variables);
                break;
            case BoundStaticMemberAccessExpression member:
                VisitExpression(member.Receiver, variables);
                break;
            case BoundInvocationOperatorExpression invocation:
                VisitExpression(invocation.Command, variables);
                foreach (var argument in invocation.Arguments) VisitExpression(argument, variables);
                break;
            case BoundScriptBlockExpression:
            case BoundErrorExpression:
            case BoundLiteralExpression:
            case BoundVariableExpression:
            case BoundTypeExpression:
                break;
        }
    }

    private static void VisitOptionalExpression(
        BoundExpression? expression,
        HashSet<SemanticSymbol> variables)
    {
        if (expression is not null) VisitExpression(expression, variables);
    }
}
