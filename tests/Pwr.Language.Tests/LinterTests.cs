using Pwr.Language.Linting;

namespace Pwr.Language.Tests;

public sealed class LinterTests
{
    [Test]
    public async Task ReportsUnusedVariablesAndParameters()
    {
        using var compilation = Compilation.CreateScript(
            "function Test($unused) { $value = 1 }", LanguageOptions.PowerShell);

        var diagnostics = compilation.GetLintDiagnostics();

        await Assert.That(diagnostics.Select(diagnostic => diagnostic.Id))
            .IsEquivalentTo(["PWR2002", "PWR2001"]);
    }

    [Test]
    public async Task DoesNotReportSymbolsThatAreRead()
    {
        using var compilation = Compilation.CreateScript(
            "function Test($value) { $copy = $value; $copy }; Test 1",
            LanguageOptions.PowerShell);

        await Assert.That(compilation.GetLintDiagnostics()).IsEmpty();
    }

    [Test]
    public async Task RecoveredInlineIfUsesDoNotProduceUnusedVariableWarnings()
    {
        using var compilation = Compilation.CreateScript(
            "$RebuildSteps = @(1, 2); " +
            "$rebuild = if ($SkipRestore) { @($RebuildSteps) } else { $RebuildSteps }",
            LanguageOptions.PowerShell);

        var diagnostics = compilation.GetLintDiagnostics();

        await Assert.That(diagnostics.Any(diagnostic =>
            diagnostic.Id == "PWR2001" && diagnostic.Message.Contains("$RebuildSteps",
                StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ExpandableStringUsesDoNotProduceUnusedVariableWarnings()
    {
        using var compilation = Compilation.CreateScript(
            "$name = 'PWR'; \"Hello $name\"", LanguageOptions.PowerShell);

        await Assert.That(compilation.GetLintDiagnostics()).IsEmpty();
    }

    [Test]
    public async Task PreferenceVariableAssignmentsAreRuntimeUses()
    {
        using var compilation = Compilation.CreateScript(
            "$ErrorActionPreference = 'Stop'", LanguageOptions.PowerShell);

        await Assert.That(compilation.GetLintDiagnostics()).IsEmpty();
    }

    [Test]
    public async Task ReportsEveryUnreachableStatement()
    {
        using var compilation = Compilation.CreateScript(
            "function Test { return 1; $first = 2; $second = 3 }",
            LanguageOptions.PowerShell);

        var diagnostics = compilation.GetLintDiagnostics()
            .Where(diagnostic => diagnostic.Id == "PWR2003")
            .ToArray();

        await Assert.That(diagnostics).Count().IsEqualTo(2);
    }

    [Test]
    public async Task ValidatesLabelTargetsCaseInsensitively()
    {
        using var valid = Compilation.CreateScript(
            ":outer while ($true) { continue OUTER }", LanguageOptions.PowerShell);
        using var invalid = Compilation.CreateScript(
            ":block if ($true) { break block }", LanguageOptions.PowerShell);

        await Assert.That(valid.GetLintDiagnostics()
            .Any(diagnostic => diagnostic.Id is "PWR2004" or "PWR2005")).IsFalse();
        await Assert.That(invalid.GetLintDiagnostics()
            .Any(diagnostic => diagnostic.Id == "PWR2004")).IsTrue();
    }

    [Test]
    public async Task ReportsUnknownContinueLabelAndEmptyCatch()
    {
        using var compilation = Compilation.CreateScript(
            "while ($true) { continue missing }; try { throw 'x' } catch {}",
            LanguageOptions.PowerShell);

        var ids = compilation.GetLintDiagnostics().Select(diagnostic => diagnostic.Id).ToArray();

        await Assert.That(ids).Contains("PWR2005");
        await Assert.That(ids).Contains("PWR2006");
    }
}
