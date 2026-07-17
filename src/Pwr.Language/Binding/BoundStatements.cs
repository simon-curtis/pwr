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

public sealed class BoundBreakStatement : BoundStatement
{
    public override BoundKind Kind => BoundKind.BreakStatement;
}

public sealed class BoundContinueStatement : BoundStatement
{
    public override BoundKind Kind => BoundKind.ContinueStatement;
}

public sealed class BoundReturnStatement(BoundExpression? expression) : BoundStatement
{
    public override BoundKind Kind => BoundKind.ReturnStatement;
    public BoundExpression? Expression { get; } = expression;
}

public sealed class BoundFunctionDeclaration(
    SemanticSymbol function,
    IReadOnlyList<SemanticSymbol> parameters,
    BoundBlockStatement body) : BoundStatement
{
    public override BoundKind Kind => BoundKind.FunctionDeclaration;
    public SemanticSymbol Function { get; } = function;
    public IReadOnlyList<SemanticSymbol> Parameters { get; } = parameters;
    public BoundBlockStatement Body { get; } = body;
}
