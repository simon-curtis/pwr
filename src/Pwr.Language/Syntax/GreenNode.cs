using Pwr.Language.Text;

namespace Pwr.Language.Syntax;

internal readonly record struct GreenNode(
    SyntaxKind OpenKind,
    TextSpan OpenSpan,
    SyntaxKind CloseKind,
    TextSpan CloseSpan,
    int FirstChild,
    int NextSibling);
