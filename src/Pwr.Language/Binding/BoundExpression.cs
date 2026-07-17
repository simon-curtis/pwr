using Pwr.Language.Semantics;

namespace Pwr.Language.Binding;

public abstract class BoundExpression : BoundNode
{
    public abstract TypeSymbol Type { get; }
}
