using Pwr.Language.Semantics;

namespace Pwr.Language.Binding;

internal abstract class BoundExpression : BoundNode
{
    public abstract TypeSymbol Type { get; }
}
