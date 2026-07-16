namespace Pwr.Language.Binding;

internal enum BoundKind
{
    VariableDeclaration,
    AssignmentStatement,
    ExpressionStatement,
    LiteralExpression,
    VariableExpression,
    UnaryExpression,
    BinaryExpression,
}
