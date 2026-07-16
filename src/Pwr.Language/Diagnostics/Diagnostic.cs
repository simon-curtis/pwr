using Pwr.Language.Text;

namespace Pwr.Language.Diagnostics;

public sealed record Diagnostic(TextSpan Span, string Message);
