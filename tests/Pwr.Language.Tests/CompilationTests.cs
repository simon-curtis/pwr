using Pwr.Language.Runtime;

namespace Pwr.Language.Tests;

public sealed class CompilationTests
{
    [Test]
    public async Task Evaluate_FunctionCall_UsesBoundDeclarationAndReturn()
    {
        const string source = """
            Get-Double 21
            function Get-Double([int]$value) { return $value * 2 }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_BranchAndLoop_ExecuteBoundControlFlow()
    {
        const string source = """
            $result = 0
            if ($true) {
                foreach ($item in @(1, 2, 3)) { $result = $item }
            }
            $result
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(result.Value).IsEqualTo(3L);
    }

    [Test]
    public async Task Evaluate_UnresolvedCommand_ReturnsDiagnosticsWithoutThrowing()
    {
        const string source = """
            $ArmDir = 'C:\arm\scripts'
            $Installer = (Resolve-Path (Join-Path $ArmDir '..\..\Installer')).Path
            """;

        using var compilation = Compilation.CreateScript(source);

        var result = compilation.Evaluate();

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(result.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("could not be resolved", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments("1 + 2 * 3", 7L)]
    [Arguments("(1 + 2) * 3", 9L)]
    [Arguments("-10 + 3", -7L)]
    [Arguments("'hello' + ' world'", "hello world")]
    [Arguments("$true", true)]
    public async Task Evaluate_Expression_UsesExpectedSemantics(string source, object expected)
    {
        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(result.Value).IsEqualTo(expected);
    }

    [Test]
    public async Task Evaluate_PowerShellAssignment_PersistsValueWithinScript()
    {
        const string source = "$value = 21 * 2\n$value";

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_TypedDeclaration_BindsDeclaredType()
    {
        const string source = "let $answer: int = 40 + 2\n$answer";

        var result = Compilation.CreateScript(source, LanguageOptions.Typed).Evaluate();

        await Assert.That(result.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_TypedDeclaration_ReportsTypeMismatch()
    {
        const string source = "let $answer: int = 'forty-two'";

        var result = Compilation.CreateScript(source, LanguageOptions.Typed).Evaluate();

        await Assert.That(result.Diagnostics).Count().IsEqualTo(1);
        await Assert.That(result.Diagnostics.Single().Message).Contains("Cannot assign");
    }

    [Test]
    public async Task Evaluate_Session_PersistsValuesAcrossCompilations()
    {
        var session = new EvaluationSession();
        var assignment = Compilation.CreateScript("$value = 42").Evaluate(session);
        var read = Compilation.CreateScript("$value").Evaluate(session);

        await Assert.That(assignment.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(read.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(read.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_RemainingStructuredControlFlow_ExecutesBoundNodes()
    {
        const string source = """
            $result = 0
            for ($i = 0; $i -lt 3; $i++) { $result = $result + 1 }
            do { $result = $result + 1 } until ($result -ge 4)
            switch ($result) { 4 { $result = 40 } default { $result = -1 } }
            try { throw 'failure' } catch { $result = $result + 2 } finally { $done = $true }
            $result
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_TypedCatchAndRegexSwitch_UseBoundMetadata()
    {
        const string source = """
            $result = 0
            switch -Regex ('answer-42') { '^answer-' { $result = 40; break } default { $result = -1 } }
            try { throw 'failure' } catch [System.Exception] { $result = $result + 2 }
            $result
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_FunctionBodyParamBlock_BindsCallArguments()
    {
        const string source = """
            function Get-Double { param([int]$value) return $value * 2 }
            Get-Double 21
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_NamedAndSwitchFunctionArguments_UseBoundParameterMap()
    {
        const string source = """
            function Get-Value([int]$Value, [switch]$Double) {
                if ($Double) { return $Value * 2 }
                return $Value
            }
            Get-Value -Double -Value 21
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_OmittedFunctionArgument_UsesBoundDefaultValue()
    {
        const string source = """
            function Get-Value([int]$Value = 42) { return $Value }
            Get-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_CastIndexAndMemberInvocation_ExecuteBoundExpressions()
    {
        const string source = """
            $values = @(41, 1)
            $answer = [int]$values[0] + $values[1]
            $text = ' 42 '
            $text.Trim()
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("42");
    }
}
