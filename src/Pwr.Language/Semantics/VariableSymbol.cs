namespace Pwr.Language.Semantics;

internal sealed record VariableSymbol(string Name, TypeSymbol Type, bool IsExplicitlyTyped);
