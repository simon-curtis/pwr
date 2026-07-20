using Pwr.Language.Semantics;

namespace Pwr.Language.Binding;

public sealed class BoundErrorStatement : BoundStatement
{
    public override BoundKind Kind => BoundKind.ErrorStatement;
}

public sealed class BoundBlockStatement(IReadOnlyList<BoundStatement> statements) : BoundStatement
{
    public override BoundKind Kind => BoundKind.BlockStatement;
    public IReadOnlyList<BoundStatement> Statements { get; } = statements;
}

public sealed class BoundVariableDeclaration(SemanticSymbol variable, BoundExpression initializer) : BoundStatement
{
    public override BoundKind Kind => BoundKind.VariableDeclaration;
    public SemanticSymbol Variable { get; } = variable;
    public BoundExpression Initializer { get; } = initializer;
}

public sealed class BoundAssignmentStatement(SemanticSymbol variable, BoundExpression expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.AssignmentStatement;
    public SemanticSymbol Variable { get; } = variable;
    public BoundExpression Expression { get; } = expression;
}

public sealed class BoundExpressionStatement(BoundExpression expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ExpressionStatement;
    public BoundExpression Expression { get; } = expression;
}

public sealed record BoundConditionalClause(BoundExpression Condition, BoundBlockStatement Body);

public sealed class BoundIfStatement(
    IReadOnlyList<BoundConditionalClause> clauses,
    BoundBlockStatement? elseBody) : BoundStatement
{
    public override BoundKind Kind => BoundKind.IfStatement;
    public IReadOnlyList<BoundConditionalClause> Clauses { get; } = clauses;
    public BoundBlockStatement? ElseBody { get; } = elseBody;
}

public sealed class BoundWhileStatement(BoundExpression condition, BoundBlockStatement body) : BoundStatement
{
    public override BoundKind Kind => BoundKind.WhileStatement;
    public BoundExpression Condition { get; } = condition;
    public BoundBlockStatement Body { get; } = body;
}

public sealed class BoundForEachStatement(
    SemanticSymbol variable,
    BoundExpression collection,
    BoundBlockStatement body) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ForEachStatement;
    public SemanticSymbol Variable { get; } = variable;
    public BoundExpression Collection { get; } = collection;
    public BoundBlockStatement Body { get; } = body;
}

public sealed class BoundForStatement(
    BoundExpression? initializer, BoundExpression? condition,
    BoundExpression? iterator, BoundBlockStatement body) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ForStatement;
    public BoundExpression? Initializer { get; } = initializer;
    public BoundExpression? Condition { get; } = condition;
    public BoundExpression? Iterator { get; } = iterator;
    public BoundBlockStatement Body { get; } = body;
}

public sealed class BoundDoStatement(BoundBlockStatement body, BoundExpression condition, bool isUntil) : BoundStatement
{
    public override BoundKind Kind => BoundKind.DoStatement;
    public BoundBlockStatement Body { get; } = body;
    public BoundExpression Condition { get; } = condition;
    public bool IsUntil { get; } = isUntil;
}

public sealed record BoundSwitchClause(BoundExpression? Label, BoundBlockStatement Body);

public sealed class BoundSwitchStatement(
    BoundExpression condition, IReadOnlyList<string> parameters, IReadOnlyList<BoundSwitchClause> clauses,
    BoundBlockStatement? defaultBody) : BoundStatement
{
    public override BoundKind Kind => BoundKind.SwitchStatement;
    public BoundExpression Condition { get; } = condition;
    public IReadOnlyList<string> Parameters { get; } = parameters;
    public IReadOnlyList<BoundSwitchClause> Clauses { get; } = clauses;
    public BoundBlockStatement? DefaultBody { get; } = defaultBody;
}

public sealed record BoundCatchClause(IReadOnlyList<TypeSymbol> Types, BoundBlockStatement Body);

public sealed class BoundTryStatement(
    BoundBlockStatement body, IReadOnlyList<BoundCatchClause> catches,
    BoundBlockStatement? finallyBody) : BoundStatement
{
    public override BoundKind Kind => BoundKind.TryStatement;
    public BoundBlockStatement Body { get; } = body;
    public IReadOnlyList<BoundCatchClause> Catches { get; } = catches;
    public BoundBlockStatement? FinallyBody { get; } = finallyBody;
}

public sealed class BoundThrowStatement(BoundExpression? expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ThrowStatement;
    public BoundExpression? Expression { get; } = expression;
}

public sealed class BoundExitStatement(BoundExpression? expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ExitStatement;
    public BoundExpression? Expression { get; } = expression;
}

public sealed class BoundAttributeStatement(
    string name, IReadOnlyList<BoundExpression> arguments) : BoundStatement
{
    public override BoundKind Kind => BoundKind.AttributeStatement;
    public string Name { get; } = name;
    public IReadOnlyList<BoundExpression> Arguments { get; } = arguments;
}

public sealed record BoundAttributeData(string Name, IReadOnlyList<BoundExpression> Arguments);

public sealed record BoundParameterMetadata(
    SemanticSymbol Symbol,
    TypeSymbol? TypeConstraint,
    IReadOnlyList<BoundAttributeData> Attributes);

public sealed class BoundParameterBlockStatement(
    IReadOnlyList<SemanticSymbol> parameters,
    IReadOnlyList<BoundParameterMetadata>? parameterMetadata = null) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ParameterBlockStatement;
    public IReadOnlyList<SemanticSymbol> Parameters { get; } = parameters;
    public IReadOnlyList<BoundParameterMetadata> ParameterMetadata { get; } = parameterMetadata ?? [];
}

public sealed class BoundBreakStatement(string? label = null) : BoundStatement
{
    public override BoundKind Kind => BoundKind.BreakStatement;
    public string? Label { get; } = label;
}

public sealed class BoundContinueStatement(string? label = null) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ContinueStatement;
    public string? Label { get; } = label;
}

public sealed class BoundLabeledStatement(string label, BoundStatement statement) : BoundStatement
{
    public override BoundKind Kind => BoundKind.LabeledStatement;
    public string Label { get; } = label;
    public BoundStatement Statement { get; } = statement;
}

public sealed class BoundReturnStatement(BoundExpression? expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ReturnStatement;
    public BoundExpression? Expression { get; } = expression;
}

public sealed class BoundFunctionDeclaration(
    SemanticSymbol function,
    IReadOnlyList<SemanticSymbol> parameters,
    BoundBlockStatement body,
    IReadOnlyList<BoundParameterMetadata>? parameterMetadata = null) : BoundStatement
{
    public override BoundKind Kind => BoundKind.FunctionDeclaration;
    public SemanticSymbol Function { get; } = function;
    public IReadOnlyList<SemanticSymbol> Parameters { get; } = parameters;
    public BoundBlockStatement Body { get; } = body;
    public IReadOnlyList<BoundParameterMetadata> ParameterMetadata { get; } = parameterMetadata ?? [];
}
