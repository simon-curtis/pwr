using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Lexing;

/// <summary>Compact internal token stored by value and relative to one SourceText.</summary>
internal readonly record struct LexedToken(SyntaxKind Kind, TextSpan Span, long IntegerValue = 0);
