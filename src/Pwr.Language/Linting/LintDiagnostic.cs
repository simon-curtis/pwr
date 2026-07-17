using Pwr.Language.Text;

namespace Pwr.Language.Linting;

public enum LintSeverity
{
    Warning,
    Error,
}

public sealed record LintDiagnostic(
    string Id,
    LintSeverity Severity,
    TextSpan Span,
    string Message);
