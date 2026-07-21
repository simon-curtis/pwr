using System.Diagnostics;
using System.Globalization;

namespace Pwr.Corpus;

internal static class CorpusGenerator
{
    public const int FullCorpusSize = 100_000;
    private const int VariantsPerCombination = 1_000;
    private const int ExpressionFamilyCount = 10;
    private const int RuntimeShapeCount = 10;

    public static CorpusCase Generate(int id)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(id);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(id, FullCorpusSize);

        var combination = id / VariantsPerCombination;
        var variant = id % VariantsPerCombination;
        var expressionFamily = combination % ExpressionFamilyCount;
        var runtimeShape = combination / ExpressionFamilyCount;
        var expression = CreateExpression(expressionFamily, variant);
        var shaped = CreateRuntimeShape(runtimeShape, id, variant, expression.Source, expression.Value);
        var source = string.Create(
            CultureInfo.InvariantCulture,
            $"# pwr-corpus id={id:D6} expression={expression.Name} shape={shaped.Name}\n{shaped.Source}\n");

        return new CorpusCase(id, expression.Name, shaped.Name, source, shaped.Value);
    }

    private static GeneratedFragment CreateExpression(int family, int variant)
    {
        var a = variant % 37 + 3L;
        var b = variant % 19 + 2L;
        var c = variant % 7 + 2L;
        var divisor = variant % 5 + 1L;

        return family switch
        {
            0 => new("addition", $"{a} + {b}", a + b),
            1 => new("subtraction", $"{a} - {b}", a - b),
            2 => new("multiplication", $"{a} * {c}", a * c),
            3 => new("grouped-precedence", $"({a} + {b}) * {c}", (a + b) * c),
            4 => new("operator-precedence", $"{a} + {b} * {c}", a + b * c),
            5 => new("mixed-subtraction", $"{a} * {c} - {b}", a * c - b),
            6 => new("unary-negation", $"-{a} + {b}", -a + b),
            7 => new("numeric-cast", $"[int]{a} + {b}", a + b),
            8 => new("nested-subtraction", $"{a} - ({b} - {c})", a - (b - c)),
            9 => new("integer-division", $"({a} * {divisor}) / {divisor}", a),
            _ => throw new UnreachableException(),
        };
    }

    private static GeneratedFragment CreateRuntimeShape(
        int shape,
        int id,
        int variant,
        string expression,
        long value)
    {
        var variable = $"$value{id:D6}";
        var delta = variant % 11 + 1L;
        var iterations = variant % 4 + 1;
        var loopTotal = (long)iterations * (iterations - 1) / 2;

        return shape switch
        {
            0 => new("direct-expression", expression, value),
            1 => new("assignment", $"{variable} = {expression}\n{variable}", value),
            2 => new(
                "compound-assignment",
                $"{variable} = {expression}\n{variable} += {delta}\n{variable}",
                value + delta),
            3 => new(
                "if-true-branch",
                $"{variable} = 0\nif ({variant} -eq {variant}) {{ {variable} = {expression} }} else {{ {variable} = -1 }}\n{variable}",
                value),
            4 => new(
                "if-false-branch",
                $"{variable} = 0\nif ({variant} -ne {variant}) {{ {variable} = -1 }} else {{ {variable} = {expression} }}\n{variable}",
                value),
            5 => new(
                "for-loop",
                $"{variable} = {expression}\nfor ($i{id:D6} = 0; $i{id:D6} -lt {iterations}; $i{id:D6}++) {{ {variable} += $i{id:D6} }}\n{variable}",
                value + loopTotal),
            6 => new(
                "while-loop",
                $"{variable} = {expression}\n$i{id:D6} = 0\nwhile ($i{id:D6} -lt {iterations}) {{ {variable} += 1; $i{id:D6}++ }}\n{variable}",
                value + iterations),
            7 => new(
                "do-until-loop",
                $"{variable} = {expression}\n$i{id:D6} = 0\ndo {{ {variable} += 1; $i{id:D6}++ }} until ($i{id:D6} -ge {iterations})\n{variable}",
                value + iterations),
            8 => new(
                "foreach-loop",
                $"{variable} = {expression}\nforeach ($item{id:D6} in @(1, 2, {iterations})) {{ {variable} += $item{id:D6} }}\n{variable}",
                value + iterations + 3),
            9 => new(
                "function-call",
                $"function Invoke-Corpus{id:D6}([int]$left, [int]$right) {{ return $left + $right }}\nInvoke-Corpus{id:D6} ({expression}) {delta}",
                value + delta),
            _ => throw new UnreachableException(),
        };
    }

    private sealed record GeneratedFragment(string Name, string Source, long Value);
}
