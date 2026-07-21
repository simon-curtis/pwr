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

public sealed record BoundCallArgument(
    SemanticSymbol Parameter,
    BoundExpression Value,
    string? SuppliedName = null);

public sealed class BoundCallExpression(
    SemanticSymbol? function,
    string name,
    IReadOnlyList<BoundExpression> arguments,
    TypeSymbol type,
    IReadOnlyList<BoundCallArgument>? parameterArguments = null) : BoundExpression
{
    public override BoundKind Kind => BoundKind.CallExpression;
    public override TypeSymbol Type { get; } = type;
    public SemanticSymbol? Function { get; } = function;
    public string Name { get; } = name;
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;
    public IReadOnlyList<BoundCallArgument> ParameterArguments { get; } = parameterArguments ?? [];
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

public sealed class BoundAssignmentExpression(
    BoundExpression target, SyntaxKind operatorKind, BoundExpression expression, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.AssignmentExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Target { get; } = target;
    public SyntaxKind OperatorKind { get; } = operatorKind;
    public BoundExpression Expression { get; } = expression;
}

public sealed class BoundPostfixUnaryExpression(
    BoundExpression operand, SyntaxKind operatorKind, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.PostfixUnaryExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Operand { get; } = operand;
    public SyntaxKind OperatorKind { get; } = operatorKind;
}

public sealed class BoundPipelineExpression(IReadOnlyList<BoundExpression> elements, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.PipelineExpression;
    public override TypeSymbol Type { get; } = type;
    public IReadOnlyList<BoundExpression> Elements { get; } = elements;
}

public sealed class BoundScriptBlockExpression(BoundBlockStatement body, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.ScriptBlockExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundBlockStatement Body { get; } = body;
}

public sealed class BoundTypeExpression(string name, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.TypeExpression;
    public override TypeSymbol Type { get; } = type;
    public string Name { get; } = name;
}

public sealed class BoundCastExpression(BoundExpression expression, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.CastExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Expression { get; } = expression;
}

public sealed class BoundIndexExpression(
    BoundExpression receiver, BoundExpression index, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.IndexExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Receiver { get; } = receiver;
    public BoundExpression Index { get; } = index;
}

public sealed class BoundInvocationExpression(
    BoundExpression target, IReadOnlyList<BoundExpression> arguments, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.InvocationExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Target { get; } = target;
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;
}

public sealed class BoundStaticMemberAccessExpression(
    BoundExpression receiver, SemanticSymbol? member, string name, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.StaticMemberAccessExpression;
    public override TypeSymbol Type { get; } = type;
    public BoundExpression Receiver { get; } = receiver;
    public SemanticSymbol? Member { get; } = member;
    public string Name { get; } = name;
}

public sealed class BoundInvocationOperatorExpression(
    SyntaxKind operatorKind, BoundExpression command,
    IReadOnlyList<BoundExpression> arguments, TypeSymbol type) : BoundExpression
{
    public override BoundKind Kind => BoundKind.InvocationOperatorExpression;
    public override TypeSymbol Type { get; } = type;
    public SyntaxKind OperatorKind { get; } = operatorKind;
    public BoundExpression Command { get; } = command;
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;
}
