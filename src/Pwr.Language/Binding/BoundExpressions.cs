using Pwr.Language.Semantics;
using Pwr.Language.Syntax;

namespace Pwr.Language.Binding;

internal sealed class BoundLiteralExpression(object? value, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.LiteralExpression;
    public override TypeSymbol Type { get; } = type;
    public object? Value { get; } = value;
}

internal sealed class BoundVariableExpression(VariableSymbol variable) : BoundExpression
{
    public override BoundKind Kind => BoundKind.VariableExpression;
    public override TypeSymbol Type => Variable.Type;
    public VariableSymbol Variable { get; } = variable;
}

internal sealed class BoundUnaryExpression(
    SyntaxKind operatorKind,
    BoundExpression operand,
    TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.UnaryExpression;
    public override TypeSymbol Type { get; } = type;
    public SyntaxKind OperatorKind { get; } = operatorKind;
    public BoundExpression Operand { get; } = operand;
}

internal sealed class BoundBinaryExpression(
    BoundExpression left,
    SyntaxKind operatorKind,
    BoundExpression right,
    TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.BinaryExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Left { get; } = left;
    public SyntaxKind OperatorKind { get; } = operatorKind;
    public BoundExpression Right { get; } = right;
}
