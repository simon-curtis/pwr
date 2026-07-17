using Pwr.Language.Semantics;
using Pwr.Language.Syntax;

namespace Pwr.Language.Binding;

public sealed class BoundErrorExpression : BoundExpression
{
    public override BoundKind Kind => BoundKind.ErrorExpression;
    public override TypeSymbol Type => TypeSymbol.Error;
}

public sealed class BoundLiteralExpression(object? value, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.LiteralExpression;
    public override TypeSymbol Type { get; } = type;
    public object? Value { get; } = value;
}

public sealed class BoundVariableExpression(SemanticSymbol variable, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.VariableExpression;
    public override TypeSymbol Type { get; } = type;
    public SemanticSymbol Variable { get; } = variable;
}

public sealed class BoundUnaryExpression(
    SyntaxKind operatorKind,
    BoundExpression operand,
    TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.UnaryExpression;
    public override TypeSymbol Type { get; } = type;
    public SyntaxKind OperatorKind { get; } = operatorKind;
    public BoundExpression Operand { get; } = operand;
}

public sealed class BoundBinaryExpression(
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

public sealed class BoundCallExpression(
    SemanticSymbol? function,
    string name,
    IReadOnlyList<BoundExpression> arguments,
    TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.CallExpression;
    public override TypeSymbol Type { get; } = type;
    public SemanticSymbol? Function { get; } = function;
    public string Name { get; } = name;
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;
}

public sealed class BoundMemberAccessExpression(
    BoundExpression receiver,
    SemanticSymbol? member,
    string name,
    TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.MemberAccessExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Receiver { get; } = receiver;
    public SemanticSymbol? Member { get; } = member;
    public string Name { get; } = name;
}

public sealed class BoundArrayExpression(IReadOnlyList<BoundExpression> elements, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.ArrayExpression;
    public override TypeSymbol Type { get; } = type;
    public IReadOnlyList<BoundExpression> Elements { get; } = elements;
}

public sealed record BoundHashtableEntry(string Key, BoundExpression Value);

public sealed class BoundHashtableExpression(
    IReadOnlyList<BoundHashtableEntry> entries,
    TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.HashtableExpression;
    public override TypeSymbol Type { get; } = type;
    public IReadOnlyList<BoundHashtableEntry> Entries { get; } = entries;
}
