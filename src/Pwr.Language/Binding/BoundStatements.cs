using Pwr.Language.Semantics;

namespace Pwr.Language.Binding;

internal sealed class BoundVariableDeclaration(VariableSymbol variable, BoundExpression initializer) : BoundStatement
{
    public override BoundKind Kind => BoundKind.VariableDeclaration;
    public VariableSymbol Variable { get; } = variable;
    public BoundExpression Initializer { get; } = initializer;
}

internal sealed class BoundAssignmentStatement(VariableSymbol variable, BoundExpression expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.AssignmentStatement;
    public VariableSymbol Variable { get; } = variable;
    public BoundExpression Expression { get; } = expression;
}

internal sealed class BoundExpressionStatement(BoundExpression expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ExpressionStatement;
    public BoundExpression Expression { get; } = expression;
}
