using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class CommandExpressionSyntax(
    SyntaxToken command,
    IReadOnlyList<ExpressionSyntax> arguments) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.CommandExpression;

    public override TextSpan Span => Arguments.Count == 0
        ? Command.Span
        : TextSpan.FromBounds(Command.Span.Start, Arguments[^1].Span.End);

    public SyntaxToken Command { get; } = command;

    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
}
