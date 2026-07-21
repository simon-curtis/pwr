using Pwr.Language.Runtime;
using Pwr.Language.Semantics;

namespace Pwr.Language.Tests;

public sealed class CompilationTests
{
    [Test]
    public async Task IsCompleteSubmission_DetectsMultiLineParserContinuation()
    {
        var incomplete = Compilation.IsCompleteSubmission(
            Pwr.Language.Text.SourceText.From("if ($true) {\n42"));
        var complete = Compilation.IsCompleteSubmission(
            Pwr.Language.Text.SourceText.From("if ($true) {\n42\n}"));

        await Assert.That(incomplete).IsFalse();
        await Assert.That(complete).IsTrue();
    }

    [Test]
    public async Task IsCompleteSubmission_DetectsMultilineCommaSwitchContinuation()
    {
        var incomplete = Compilation.IsCompleteSubmission(
            Pwr.Language.Text.SourceText.From("switch (1, 2) {\n{ $_ -eq 2 } {"));
        var complete = Compilation.IsCompleteSubmission(
            Pwr.Language.Text.SourceText.From("switch (1, 2) {\n{ $_ -eq 2 } { 'match' }\n}"));

        await Assert.That(incomplete).IsFalse();
        await Assert.That(complete).IsTrue();
    }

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
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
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
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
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
    public async Task Evaluate_Session_PersistsCompiledFunctionsAcrossCompilations()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript("""
            function Get-Double([int]$value) {
                $local = $value * 2
                return $local
            }
            """).Evaluate(session);
        var call = Compilation.CreateScript("Get-Double 21").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(declaration.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(call.Diagnostics).IsEmpty();
        await Assert.That(call.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(call.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_BytecodeFunctionLocalsDoNotOverwriteSessionGlobals()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript("""
            $local = 100
            function Get-Local([int]$value) {
                $local = $value
                return $local
            }
            """).Evaluate(session);
        var call = Compilation.CreateScript("Get-Local 42").Evaluate(session);
        var globalRead = Compilation.CreateScript("$local").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(call.Value).IsEqualTo(42L);
        await Assert.That(globalRead.Value).IsEqualTo(100L);
    }

    [Test]
    public async Task Evaluate_BytecodeFunctionsUseIndependentRecursiveFrames()
    {
        const string source = """
            function Get-Sum([int]$value) {
                if ($value -le 0) { return 0 }
                $next = $value - 1
                return $value + (Get-Sum $next)
            }
            Get-Sum 9
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(45L);
    }

    [Test]
    public async Task Evaluate_DirectSelfTailRecursionReusesTheBytecodeFrame()
    {
        const string source = """
            function Get-Count([int]$remaining, [int]$total) {
                if ($remaining -le 0) { return $total }
                $next = $remaining - 1
                $sum = $total + 1
                return Get-Count -Total $sum -Remaining $next
            }
            Get-Count 100000 0
            """;

        using var compilation = Compilation.CreateScript(source);
        var compiled = compilation.CompileBytecode();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var result = compiled.Script!.Evaluate();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        await Assert.That(compiled.Succeeded).IsTrue();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(100000L);
        await Assert.That(allocated).IsLessThan(1_000_000L);
    }

    [Test]
    public async Task Evaluate_MutualTailRecursionTrampolinesBetweenBytecodeFunctions()
    {
        const string source = """
            function Test-Even([int]$remaining) {
                if ($remaining -le 0) { return $true }
                $next = $remaining - 1
                return Test-Odd -State 7 -Remaining $next
            }
            function Test-Odd([int]$remaining, [int]$state) {
                if ($remaining -le 0) { return $false }
                $next = $remaining - 1
                $observed = $state
                return Test-Even -Remaining $next
            }
            Test-Even 100000
            """;

        using var compilation = Compilation.CreateScript(source);
        var compiled = compilation.CompileBytecode();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var result = compiled.Script!.Evaluate();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        await Assert.That(compiled.Succeeded).IsTrue();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That((bool)result.Value!).IsTrue();
        await Assert.That(allocated).IsLessThan(1_000_000L);
    }

    [Test]
    public async Task Evaluate_MutualTailRecursionTrampolinesAcrossSubmissions()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("""
            function Test-Odd([int]$Remaining) { return $false }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Test-Even([int]$Remaining) {
                if ($Remaining -le 0) { return $true }
                return Test-Odd -Remaining ($Remaining - 1)
            }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Test-Odd([int]$Remaining) {
                $padding1 = 1
                $padding2 = 2
                $padding3 = 3
                if ($Remaining -le 0) { return $false }
                return Test-Even -Remaining ($Remaining - 1)
            }
            """).Evaluate(session);
        using var compilation = Compilation.CreateScript("Test-Even 100000");
        var compiled = compilation.CompileBytecode(session);

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var result = compiled.Script!.Evaluate(session, BytecodeExecutionMode.VirtualMachine);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        await Assert.That(compiled.Succeeded).IsTrue();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That((bool)result.Value!).IsTrue();
        await Assert.That(allocated).IsLessThan(1_000_000L);
    }

    [Test]
    public async Task Evaluate_CrossSubmissionTailCallUsesLatestFunctionDefinition()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("function Get-Version { return 'old' }").Evaluate(session);
        _ = Compilation.CreateScript(
            "function Invoke-Version { return Get-Version }").Evaluate(session);
        using var compilation = Compilation.CreateScript("Invoke-Version");
        var compiled = compilation.CompileBytecode(session);

        _ = Compilation.CreateScript("function Get-Version { return 'new' }").Evaluate(session);
        var result = compiled.Script!.Evaluate(session, BytecodeExecutionMode.VirtualMachine);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("new");
    }

    [Test]
    public async Task Evaluate_CrossSubmissionTailCallRebindsLatestSignature()
    {
        var invoked = false;
        var session = new EvaluationSession();
        session.RegisterCommand("Mark-Invoked", _ =>
        {
            invoked = true;
            return CommandResult.FromOutput();
        });
        _ = Compilation.CreateScript(
            "function Get-Target([string]$Old) { return $Old }").Evaluate(session);
        _ = Compilation.CreateScript(
            "function Invoke-Target([string]$Value) { return Get-Target -Old $Value }").Evaluate(session);
        _ = Compilation.CreateScript("""
            function Get-Target([string]$New) {
                Mark-Invoked
                return $New
            }
            """).Evaluate(session);

        var result = Compilation.CreateScript("Invoke-Target value").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Single()).Contains("has no parameter named '-Old'");
        await Assert.That(invoked).IsFalse();
    }

    [Test]
    public async Task Evaluate_CrossSubmissionTailCallPreservesSuppliedAliasAcrossRedefinition()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("""
            function Get-Target { param([Alias('v')][string]$Old) return $Old }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Invoke-Target([string]$Value) { return Get-Target -v $Value }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Get-Target { param([Alias('v')][string]$New) return $New }
            """).Evaluate(session);

        var result = Compilation.CreateScript("Invoke-Target latest").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("latest");
    }

    [Test]
    public async Task Evaluate_CrossSubmissionTailCallSharesCurrentGlobals()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("$Shared = 1").Evaluate(session);
        _ = Compilation.CreateScript("""
            function Add-Shared([int]$Value) { return $Shared + $Value }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Invoke-Shared([int]$Value) { return Add-Shared -Value $Value }
            """).Evaluate(session);

        var result = Compilation.CreateScript("$Shared = 40; Invoke-Shared 2").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_CrossSubmissionTailCallPreservesBindingSequence()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("""
            function Add-Value(
                [ValidateRange(1, 5)][int]$Value,
                [int]$Increment = 1) { return $Value + $Increment }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Invoke-Value([string]$Value) { return Add-Value -Value $Value }
            """).Evaluate(session);

        var valid = Compilation.CreateScript("Invoke-Value '04'").Evaluate(session);
        var invalid = Compilation.CreateScript("Invoke-Value '9'").Evaluate(session);

        await Assert.That(valid.Diagnostics).IsEmpty();
        await Assert.That(valid.Value).IsEqualTo(5L);
        await Assert.That(invalid.Value).IsNull();
        await Assert.That(invalid.ErrorOutput.Single()).Contains("ValidateRange");
    }

    [Test]
    public async Task Evaluate_NonTailCrossSubmissionCallsRetainOrdinaryFrames()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("function Add-Odd([int]$Remaining) { return 0 }").Evaluate(session);
        _ = Compilation.CreateScript("""
            function Add-Even([int]$Remaining) {
                if ($Remaining -le 0) { return 0 }
                return (Add-Odd -Remaining ($Remaining - 1)) + 1
            }
            """).Evaluate(session);
        _ = Compilation.CreateScript("""
            function Add-Odd([int]$Remaining) {
                if ($Remaining -le 0) { return 0 }
                return (Add-Even -Remaining ($Remaining - 1)) + 1
            }
            """).Evaluate(session);

        var result = Compilation.CreateScript("Add-Even 100").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(100L);
    }

    [Test]
    public async Task Evaluate_CrossSubmissionTailTransitionObservesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        session.RegisterCommand("Stop-Run", _ =>
        {
            cancellation.Cancel();
            return CommandResult.FromOutput(0L);
        }, TypeSymbol.Int);
        _ = Compilation.CreateScript(
            "function Get-Target([int]$Value) { return $Value }").Evaluate(session);
        _ = Compilation.CreateScript("""
            function Invoke-Target {
                $value = Stop-Run
                return Get-Target -Value $value
            }
            """).Evaluate(session);
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("Invoke-Target").Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
    }

    [Test]
    public async Task Evaluate_TailCallTransitionObservesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        session.RegisterCommand("Stop-Run", _ =>
        {
            cancellation.Cancel();
            return CommandResult.FromOutput(0L);
        }, TypeSymbol.Int);
        const string source = """
            function Invoke-Tail([int]$remaining) {
                if ($remaining -le 0) { return 0 }
                $next = Stop-Run
                return Invoke-Tail $next
            }
            Invoke-Tail 1
            """;
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript(source).Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
    }

    [Test]
    public async Task Evaluate_BytecodeLoopsPatchBreakAndContinueTargets()
    {
        const string source = """
            $result = 0
            for ($i = 0; $i -lt 6; $i++) {
                if ($i -eq 2) { continue }
                if ($i -eq 5) { break }
                $result += $i
            }
            do { $result++ } until ($result -ge 9)
            $result
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(9L);
    }

    [Test]
    public async Task CompileBytecode_ReusesLoweredProgramAcrossExecutions()
    {
        using var compilation = Compilation.CreateScript("$counter = 40 + 2\n$counter");
        var compiled = compilation.CompileBytecode();
        var session = new EvaluationSession();

        var first = compiled.Script!.Evaluate(session);
        var second = compiled.Script.Evaluate(session);

        await Assert.That(compiled.Succeeded).IsTrue();
        await Assert.That(first.Engine).IsEqualTo(ExecutionEngine.TieredJit);
        await Assert.That(first.Value).IsEqualTo(42L);
        await Assert.That(second.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task CompileBytecode_CanForcePortableVirtualMachineExecution()
    {
        using var compilation = Compilation.CreateScript("$counter = 40 + 2\n$counter");
        var compiled = compilation.CompileBytecode();

        var automatic = compiled.Script!.Evaluate();
        var virtualMachine = compiled.Script.Evaluate(
            executionMode: BytecodeExecutionMode.VirtualMachine);

        await Assert.That(automatic.Engine).IsEqualTo(ExecutionEngine.TieredJit);
        await Assert.That(virtualMachine.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(virtualMachine.Value).IsEqualTo(automatic.Value);
        await Assert.That(virtualMachine.Output).IsEquivalentTo(automatic.Output);
    }

    [Test]
    public async Task CompileBytecode_PreservesNonIntegerResultsAcrossExecutionModes()
    {
        using var booleanCompilation = Compilation.CreateScript("1 -lt 2");
        using var noOutputCompilation = Compilation.CreateScript("$counter = 42");
        var booleanScript = booleanCompilation.CompileBytecode().Script!;
        var noOutputScript = noOutputCompilation.CompileBytecode().Script!;

        var automaticBoolean = booleanScript.Evaluate();
        var forcedBoolean = booleanScript.Evaluate(
            executionMode: BytecodeExecutionMode.VirtualMachine);
        var noOutput = noOutputScript.Evaluate();

        await Assert.That(automaticBoolean.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That((bool)automaticBoolean.Value!).IsTrue();
        await Assert.That((bool)forcedBoolean.Value!).IsTrue();
        await Assert.That(noOutput.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(noOutput.Value).IsNull();
        await Assert.That(noOutput.Output).IsEmpty();
    }

    [Test]
    public async Task CompileBytecode_ReportsUnsupportedConstructWithoutSourceError()
    {
        using var compilation = Compilation.CreateScript("trap { 42 }");

        var compiled = compilation.CompileBytecode();

        await Assert.That(compiled.Succeeded).IsFalse();
        await Assert.That(compiled.Diagnostics).IsEmpty();
        await Assert.That(compiled.UnsupportedFeature).Contains("TrapStatement");
    }

    [Test]
    public async Task Evaluate_IntrinsicCommandProducesSuccessOutputThroughBytecode()
    {
        var result = Compilation.CreateScript("Write-Output 42").Evaluate(new EvaluationSession());

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_PreservesEveryTopLevelSuccessOutput()
    {
        var result = Compilation.CreateScript("Write-Output 1\nWrite-Output 2")
            .Evaluate(new EvaluationSession());

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(2L);
        await Assert.That(result.Output).IsEquivalentTo([(object?)1L, (object?)2L]);
    }

    [Test]
    public async Task Evaluate_PipelinePassesEveryInputValueToCommandStage()
    {
        var result = Compilation.CreateScript("@(1, 2, 3) | Write-Output")
            .Evaluate(new EvaluationSession());

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            [(object?)1L, (object?)2L, (object?)3L]);
    }

    [Test]
    public async Task Evaluate_SessionCommandCanTransformPipelineInput()
    {
        var session = new EvaluationSession();
        session.RegisterCommand("Add-Prefix", context => new CommandResult(
            context.PipelineInput.Select(value => $"item:{value}").Cast<object?>().ToArray(),
            []), TypeSymbol.StringArray);

        var result = Compilation.CreateScript("@('a', 'b') | Add-Prefix").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            [(object?)"item:a", (object?)"item:b"]);
    }

    [Test]
    public async Task Evaluate_NonTerminatingCommandErrorsUseSeparateErrorOutput()
    {
        var result = Compilation.CreateScript("Write-Error 'failed'")
            .Evaluate(new EvaluationSession());

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput).IsEquivalentTo(["failed"]);
    }

    [Test]
    public async Task Evaluate_PipelineDoesNotMaterializeUpstreamBeforeNextStage()
    {
        var session = new EvaluationSession();
        session.RegisterCommand("Get-Lazy", _ => new CommandResult(GetLazyValues(), []));
        session.RegisterCommand("Select-First", context => new CommandResult(
            context.PipelineInput.Take(1), []));

        var result = Compilation.CreateScript("Get-Lazy | Select-First").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(1L);
        await Assert.That(result.Output).IsEquivalentTo([(object?)1L]);
    }

    [Test]
    public async Task Evaluate_AsyncPipelineUsesBoundedPlanAndPreservesOrder()
    {
        const int count = 64;
        using var release = new SemaphoreSlim(0, count);
        var firstConsumer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new EvaluationSession { PipelineCapacity = 4 };
        session.RegisterAsyncCommand("Get-Async", _ =>
            ValueTask.FromResult(AsyncCommandResult.FromOutput(GenerateAsync(count))));
        session.RegisterAsyncCommand(
            "Copy-Async",
            async context =>
            {
                firstConsumer.TrySetResult();
                await release.WaitAsync(context.CancellationToken);
                return AsyncCommandResult.FromOutput(context.BoundParameters["$Value"]);
            },
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
            ]);

        var evaluation = Task.Run(() =>
            Compilation.CreateScript("Get-Async | Copy-Async").Evaluate(session));
        await firstConsumer.Task.WaitAsync(TimeSpan.FromSeconds(5));
        release.Release(count);
        var result = await evaluation.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            Enumerable.Range(0, count).Select(index => (object?)(long)index).ToArray());
        await Assert.That(session.LastPipelineMetrics).IsNotNull();
        await Assert.That(session.LastPipelineMetrics!.Capacity).IsEqualTo(4);
        await Assert.That(session.LastPipelineMetrics.MaximumBufferedRecords).IsLessThanOrEqualTo(4);
        await Assert.That(session.LastPipelineMetrics.StageCount).IsEqualTo(3);
        await Assert.That(session.LastPipelineMetrics.LiveStages).IsEqualTo(0);
        await Assert.That(session.LastPipelineMetrics.WasCanceled).IsFalse();
        await Assert.That(session.LastPipelineMetrics.Stages.Select(stage => stage.Identity).ToArray())
            .IsEquivalentTo(["source", "Get-Async", "Copy-Async"]);
        await Assert.That(session.LastPipelineMetrics.Stages.All(stage =>
            stage.State == PipelineStageState.Completed)).IsTrue();
    }

    [Test]
    public async Task Evaluate_SynchronousManagedPipelineRetainsDirectPullFastPath()
    {
        var session = new EvaluationSession { PipelineCapacity = 1 };
        session.RegisterCommand("Get-Sync", _ => new CommandResult(
            Enumerable.Range(0, 32).Select(index => (object?)(long)index), []));
        session.RegisterCommand(
            "Copy-Sync",
            context => CommandResult.FromOutput(context.BoundParameters["$Value"]),
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
            ]);

        var result = Compilation.CreateScript("Get-Sync | Copy-Sync | Copy-Sync").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).Count().IsEqualTo(32);
        await Assert.That(session.LastPipelineMetrics).IsNull();
    }

    [Test]
    public async Task Evaluate_FastAsyncConsumerWaitsForGatedProducerWithoutReordering()
    {
        const int count = 8;
        using var release = new SemaphoreSlim(0, 1);
        var observed = Enumerable.Range(0, count)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var session = new EvaluationSession { PipelineCapacity = 3 };
        session.RegisterAsyncCommand("Get-Gated", context => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(GenerateGated(count, release, context.CancellationToken))));
        session.RegisterAsyncCommand(
            "Observe-Async",
            context =>
            {
                var value = (long)context.BoundParameters["$Value"]!;
                observed[(int)value].TrySetResult();
                return ValueTask.FromResult(AsyncCommandResult.FromOutput(value));
            },
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
            ]);

        var evaluation = Task.Run(() =>
            Compilation.CreateScript("Get-Gated | Observe-Async").Evaluate(session));
        for (var index = 0; index < count; index++)
        {
            release.Release();
            await observed[index].Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        var result = await evaluation.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(result.Output).IsEquivalentTo(
            Enumerable.Range(0, count).Select(index => (object?)(long)index).ToArray());
        await Assert.That(session.LastPipelineMetrics!.MaximumBufferedRecords).IsLessThanOrEqualTo(3);
        await Assert.That(session.LastPipelineMetrics.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_AsyncPipelineEarlyStopDisposesUpstreamAndEveryStage()
    {
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new EvaluationSession { PipelineCapacity = 2 };
        session.RegisterAsyncCommand("Get-Infinite", context => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(GenerateUntilDisposed(disposed, context.CancellationToken))));
        session.RegisterCommand("Select-First", context => new CommandResult(
            context.PipelineInput.Take(1), []));

        var result = Compilation.CreateScript("Get-Infinite | Select-First").Evaluate(session);
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(0L);
        await Assert.That(session.LastPipelineMetrics).IsNotNull();
        await Assert.That(session.LastPipelineMetrics!.WasCanceled).IsTrue();
        await Assert.That(session.LastPipelineMetrics.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_CancellationReleasesWriterBlockedOnFullAsyncBuffer()
    {
        using var cancellation = new CancellationTokenSource();
        using var consumerGate = new SemaphoreSlim(0, 1);
        var writerBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new EvaluationSession
        {
            CancellationToken = cancellation.Token,
            PipelineCapacity = 2,
        };
        session.RegisterAsyncCommand("Get-Fast", context => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(GeneratePastCapacity(
                session.PipelineCapacity, writerBlocked, context.CancellationToken))));
        session.RegisterAsyncCommand(
            "Wait-Consumer",
            async context =>
            {
                consumerStarted.TrySetResult();
                await consumerGate.WaitAsync(context.CancellationToken);
                return AsyncCommandResult.FromOutput(context.BoundParameters["$Value"]);
            },
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
            ]);

        var evaluation = Task.Run(() =>
            Compilation.CreateScript("Get-Fast | Wait-Consumer").Evaluate(session));
        await consumerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await writerBlocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(session.ActivePipelineCount).IsEqualTo(1);
        cancellation.Cancel();
        var wasCanceled = false;
        try
        {
            _ = await evaluation.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await session.WaitForPipelinesAsync();
        await Assert.That(wasCanceled).IsTrue();
        await Assert.That(session.ActivePipelineCount).IsEqualTo(0);
        await Assert.That(session.LastPipelineMetrics).IsNotNull();
        await Assert.That(session.LastPipelineMetrics!.MaximumBufferedRecords).IsLessThanOrEqualTo(2);
        await Assert.That(session.LastPipelineMetrics.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_CancellationReleasesReaderBlockedOnEmptyAsyncBuffer()
    {
        using var cancellation = new CancellationTokenSource();
        var producerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new EvaluationSession
        {
            CancellationToken = cancellation.Token,
            PipelineCapacity = 2,
        };
        session.RegisterAsyncCommand("Wait-Producer", context => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(WaitForCancellation(producerStarted, context.CancellationToken))));

        var evaluation = Task.Run(() =>
            Compilation.CreateScript("Wait-Producer | Out-String").Evaluate(session));
        await producerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(session.ActivePipelineCount).IsEqualTo(1);
        cancellation.Cancel();
        var wasCanceled = false;
        try
        {
            _ = await evaluation.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await session.WaitForPipelinesAsync();
        await Assert.That(wasCanceled).IsTrue();
        await Assert.That(session.ActivePipelineCount).IsEqualTo(0);
        await Assert.That(session.LastPipelineMetrics).IsNotNull();
        await Assert.That(session.LastPipelineMetrics!.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_AsyncPipelineBindingErrorsContinueOrStopAndRemainSeparate()
    {
        var session = new EvaluationSession { PipelineCapacity = 2 };
        session.RegisterAsyncCommand(
            "Convert-Async",
            context =>
            {
                var value = (long)context.BoundParameters["$Value"]!;
                return ValueTask.FromResult(new AsyncCommandResult(
                    GenerateAsyncResult(value),
                    value == 2 ? ["record-two"] : []));
            },
            TypeSymbol.Int,
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, Mandatory: true, ValueFromPipeline: true),
                new CommandParameter("ErrorAction", TypeSymbol.String, Aliases: ["ea"]),
            ]);

        var continued = Compilation.CreateScript("@('1', 'bad', '2') | Convert-Async")
            .Evaluate(session);
        var stopped = Compilation.CreateScript("""
            try { @('1', 'bad', '2') | Convert-Async -ErrorAction Stop }
            catch { 'caught' }
            """).Evaluate(session);

        await Assert.That(continued.Diagnostics).IsEmpty();
        await Assert.That((object?[])continued.Value!).IsEquivalentTo([(object?)1L, 2L]);
        await Assert.That(continued.ErrorOutput).Count().IsEqualTo(2);
        await Assert.That(continued.ErrorOutput.Any(error =>
            error.Contains("'bad'", StringComparison.Ordinal))).IsTrue();
        await Assert.That(continued.ErrorOutput).Contains("record-two");
        await Assert.That(stopped.Diagnostics).IsEmpty();
        await Assert.That(stopped.Output).Count().IsEqualTo(2);
        await Assert.That(stopped.Output[0]).IsEqualTo(1L);
        await Assert.That(stopped.Output[1]).IsEqualTo("caught");
        await Assert.That(session.LastPipelineMetrics!.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_AsyncPipelineKeepsEveryNonSuccessStreamSeparate()
    {
        var session = new EvaluationSession { PipelineCapacity = 2 };
        session.RegisterAsyncCommand("Write-Streams", _ => ValueTask.FromResult(
            new AsyncCommandResult(
                GenerateAsyncResult(42),
                ["error"],
                Streams: new CommandStreamOutput(
                    Warnings: ["warning"],
                    Verbose: ["verbose"],
                    Debug: ["debug"],
                    Information: ["information"],
                    Progress: ["progress"]))));

        var result = Compilation.CreateScript("Write-Streams").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).IsEquivalentTo([(object?)42L]);
        await Assert.That(result.ErrorOutput).IsEquivalentTo(["error"]);
        await Assert.That(result.WarningOutput).IsEquivalentTo(["warning"]);
        await Assert.That(result.VerboseOutput).IsEquivalentTo(["verbose"]);
        await Assert.That(result.DebugOutput).IsEquivalentTo(["debug"]);
        await Assert.That(result.InformationOutput).IsEquivalentTo(["information"]);
        await Assert.That(result.ProgressOutput).IsEquivalentTo(["progress"]);
    }

    [Test]
    public async Task Evaluate_RepeatedAsyncPipelineCancellationLeavesSessionReusable()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new EvaluationSession { PipelineCapacity = 2 };
        session.RegisterAsyncCommand("Wait-Async", context => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(WaitForCancellation(started, context.CancellationToken))));
        session.RegisterAsyncCommand("Get-One", _ => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(1L)));

        for (var iteration = 0; iteration < 3; iteration++)
        {
            using var cancellation = new CancellationTokenSource();
            session.CancellationToken = cancellation.Token;
            started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var evaluation = Task.Run(() => Compilation.CreateScript("Wait-Async").Evaluate(session));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try
            {
                _ = await evaluation.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException) { }
            await Assert.That(session.LastPipelineMetrics!.LiveStages).IsEqualTo(0);
        }

        session.CancellationToken = CancellationToken.None;
        var successful = Compilation.CreateScript("Get-One").Evaluate(session);
        await Assert.That(successful.Diagnostics).IsEmpty();
        await Assert.That(successful.Value).IsEqualTo(1L);
        await Assert.That(session.LastPipelineMetrics!.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_AsyncEmptyScalarAndThrowingSourcesCompleteDeterministically()
    {
        var session = new EvaluationSession { PipelineCapacity = 2 };
        session.RegisterAsyncCommand("Get-Empty", _ => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(GenerateAsync(0))));
        session.RegisterAsyncCommand("Get-Scalar", _ => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(42L)));
        session.RegisterAsyncCommand("Get-Throwing", context => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(GenerateThenThrow(context.CancellationToken))));

        var result = Compilation.CreateScript("""
            Get-Empty
            Get-Scalar
            try { Get-Throwing } catch { 'caught' }
            """).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).Count().IsEqualTo(3);
        await Assert.That(result.Output[0]).IsEqualTo(42L);
        await Assert.That(result.Output[1]).IsEqualTo(1L);
        await Assert.That(result.Output[2]).IsEqualTo("caught");
        await Assert.That(session.LastPipelineMetrics).IsNotNull();
        await Assert.That(session.LastPipelineMetrics!.LiveStages).IsEqualTo(0);
        await Assert.That(session.LastPipelineMetrics.Stages.Any(stage =>
            stage.State == PipelineStageState.Faulted &&
            stage.Error!.Contains("source-failed", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackConsumesBoundedAsyncPipeline()
    {
        var session = new EvaluationSession { PipelineCapacity = 2 };
        session.RegisterAsyncCommand("Get-Async", _ => ValueTask.FromResult(
            AsyncCommandResult.FromOutput(GenerateAsync(3))));
        session.RegisterAsyncCommand(
            "Copy-Async",
            context => ValueTask.FromResult(AsyncCommandResult.FromOutput(
                context.BoundParameters["$Value"])),
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
            ]);

        var result = Compilation.CreateScript("trap { }\nGet-Async | Copy-Async").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)0L, 1L, 2L]);
        await Assert.That(session.LastPipelineMetrics!.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_UserFunctionBindsAndConvertsEveryPipelineRecordInBytecode()
    {
        const string source = """
            function Convert-Value {
                param([Parameter(ValueFromPipeline = $true, Mandatory = $true)][int]$Value)
                return $Value * 2
            }
            @('1', '2', '3') | Convert-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            [(object?)2L, (object?)4L, (object?)6L]);
    }

    [Test]
    public async Task Evaluate_UserFunctionBindsPipelinePropertiesByCanonicalNameAndAlias()
    {
        const string source = """
            function Get-RecordName {
                param(
                    [Parameter(ValueFromPipelineByPropertyName = $true, Mandatory = $true)]
                    [Alias('Label')]
                    [string]$Name)
                return $Name
            }
            @(@{ Label = 'first' }, @{ Name = 'second' }) | Get-RecordName
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            [(object?)"first", (object?)"second"]);
    }

    [Test]
    public async Task Evaluate_ExactPipelineTypeSelectsSetBeforeDefaultAndConversionPhases()
    {
        const string source = """
            function Select-Input {
                [CmdletBinding(DefaultParameterSetName = 'Text')]
                param(
                    [Parameter(ParameterSetName = 'Text', ValueFromPipeline = $true)][string]$Text,
                    [Parameter(ParameterSetName = 'Object', ValueFromPipeline = $true)][object]$Object)
                return $Object
            }
            42 | Select-Input
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_PipelineRecordCanBindMultipleByValueParametersAcrossPhases()
    {
        const string source = """
            function Copy-InPhases {
                param(
                    [Parameter(ValueFromPipeline = $true)][string]$Converted,
                    [Parameter(ValueFromPipeline = $true)][object]$Exact)
                return @($Converted, $Exact)
            }
            42 | Copy-InPhases
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)"42", (object?)42L]);
    }

    [Test]
    public async Task Evaluate_ExplicitFunctionArgumentWinsOverPipelineBindingForEveryRecord()
    {
        const string source = """
            function Select-Value {
                param([Parameter(ValueFromPipeline = $true)][int]$Value)
                return $Value
            }
            @(1, 2) | Select-Value -Value 9
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)9L, (object?)9L]);
    }

    [Test]
    public async Task Evaluate_PipelineConversionErrorSkipsOnlyTheFailingFunctionRecord()
    {
        const string source = """
            function Convert-Value {
                param([Parameter(ValueFromPipeline = $true, Mandatory = $true)][int]$Value)
                return $Value
            }
            @('1', 'bad', '3') | Convert-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)1L, (object?)3L]);
        await Assert.That(result.ErrorOutput).Count().IsEqualTo(1);
        await Assert.That(result.ErrorOutput[0]).Contains("Cannot convert value 'bad'");
    }

    [Test]
    public async Task Evaluate_PipelineFunctionRemainsLazyWhenDownstreamStopsEarly()
    {
        var session = new EvaluationSession();
        session.RegisterCommand("Get-Lazy", _ => new CommandResult(GetLazyValues(), []));
        session.RegisterCommand("Select-First", context => new CommandResult(
            context.PipelineInput.Take(1), []));
        const string source = """
            function Copy-Value {
                param([Parameter(ValueFromPipeline = $true)][int]$Value)
                return $Value
            }
            Get-Lazy | Copy-Value | Select-First
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(1L);
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackBindsPipelineRecordsLazily()
    {
        const string source = """
            function Convert-Value {
                param([Parameter(ValueFromPipeline = $true, Mandatory = $true)][int]$Value)
                trap { }
                return $Value * 2
            }
            @(1, 2, 3) | Convert-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            [(object?)2L, (object?)4L, (object?)6L]);
    }

    [Test]
    public async Task Evaluate_InterpreterPipelineDoesNotPullPastDownstreamEarlyStop()
    {
        var session = new EvaluationSession();
        session.RegisterCommand("Get-Lazy", _ => new CommandResult(GetLazyValues(), []));
        session.RegisterCommand("Select-First", context => new CommandResult(
            context.PipelineInput.Take(1), []));
        const string source = """
            function Copy-Value {
                param([Parameter(ValueFromPipeline = $true)][int]$Value)
                trap { }
                return $Value
            }
            Get-Lazy | Copy-Value | Select-First
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo(1L);
    }

    [Test]
    public async Task Evaluate_PersistedFunctionRetainsPipelineBindingMetadata()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript("""
            function Convert-Value {
                param([Parameter(ValueFromPipeline = $true, Mandatory = $true)][int]$Value)
                return $Value * 2
            }
            """).Evaluate(session);

        var call = Compilation.CreateScript("@(1, 2, 3) | Convert-Value").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(call.Diagnostics).IsEmpty();
        await Assert.That((object?[])call.Value!).IsEquivalentTo(
            [(object?)2L, (object?)4L, (object?)6L]);
    }

    [Test]
    public async Task Evaluate_RegisteredCommandBindsPropertiesAndInvokesHandlerPerRecord()
    {
        var invocations = 0;
        var session = new EvaluationSession();
        session.RegisterCommand("Get-Records", _ => new CommandResult(
            [new PipelineRecord("first", "1"), new PipelineRecord("second", "2")], []));
        session.RegisterCommand(
            "Convert-Record",
            context =>
            {
                invocations++;
                var record = (PipelineRecord)context.PipelineInput.Single()!;
                return CommandResult.FromOutput(
                    $"{context.BoundParameters["$Name"]}:{context.BoundParameters["$Count"]}:{record.Label}");
            },
            TypeSymbol.String,
            parameters:
            [
                new CommandParameter(
                    "Name",
                    TypeSymbol.String,
                    Aliases: ["Label"],
                    ValueFromPipelineByPropertyName: true),
                new CommandParameter(
                    "Count",
                    TypeSymbol.Int,
                    ValueFromPipelineByPropertyName: true),
            ]);

        var result = Compilation.CreateScript("Get-Records | Convert-Record").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(invocations).IsEqualTo(2);
        await Assert.That((object?[])result.Value!).IsEquivalentTo(
            [(object?)"first:1:first", (object?)"second:2:second"]);
    }

    [Test]
    public async Task Evaluate_RegisteredPipelineCommandSelectsSetSpecificBindingBeforeDefault()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Select-Input",
            context => CommandResult.FromOutput(
                $"{context.ParameterSetName}:{context.BoundParameters["$Value"]}"),
            TypeSymbol.String,
            parameters:
            [
                new CommandParameter(
                    "Value",
                    TypeSymbol.Any,
                    ParameterSets:
                    [
                        new CommandParameterSet("Text"),
                        new CommandParameterSet("Object", ValueFromPipeline: true),
                    ]),
            ],
            defaultParameterSetName: "Text");

        var result = Compilation.CreateScript("42 | Select-Input").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("Object:42");
    }

    [Test]
    public async Task Evaluate_RegisteredPipelineCommandKeepsErrorsSeparateAndContinues()
    {
        var invocations = 0;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Test-Record",
            context =>
            {
                invocations++;
                var value = (long)context.BoundParameters["$Value"]!;
                return new CommandResult([value], value == 2 ? ["record-two"] : []);
            },
            TypeSymbol.Int,
            parameters:
            [
                new CommandParameter(
                    "Value", TypeSymbol.Int, Mandatory: true, ValueFromPipeline: true),
            ]);

        var result = Compilation.CreateScript("@('1', 'bad', '2') | Test-Record").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(invocations).IsEqualTo(2);
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)1L, (object?)2L]);
        await Assert.That(result.ErrorOutput.Count).IsEqualTo(2);
        await Assert.That(result.ErrorOutput.Any(error => error.Contains("'bad'", StringComparison.Ordinal))).IsTrue();
        await Assert.That(result.ErrorOutput).Contains("record-two");
    }

    [Test]
    public async Task Evaluate_EmptyPipelineDoesNotInvokePipelineBindingHandler()
    {
        var invocations = 0;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Test-Record",
            _ =>
            {
                invocations++;
                return CommandResult.FromOutput("unexpected");
            },
            parameters:
            [
                new CommandParameter(
                    "Value", TypeSymbol.Int, Mandatory: true, ValueFromPipeline: true),
            ]);

        var result = Compilation.CreateScript("@() | Test-Record").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsNull();
        await Assert.That(invocations).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_PipelineBindingObservesCancellationBetweenRecords()
    {
        using var cancellation = new CancellationTokenSource();
        var invocations = 0;
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        session.RegisterCommand(
            "Stop-Pipeline",
            context =>
            {
                invocations++;
                cancellation.Cancel();
                return CommandResult.FromOutput(context.BoundParameters["$Value"]);
            },
            parameters:
            [
                new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
            ]);
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("@(1, 2) | Stop-Pipeline").Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
        await Assert.That(invocations).IsEqualTo(1);
    }

    [Test]
    public async Task Evaluate_BytecodeLoopObservesSessionCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("$value = 0\nwhile ($true) { $value++ }").Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackObservesSessionCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("""
                $value = 0
                try { while ($true) { $value++ } } finally { $finished = $true }
                """).Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
    }

    [Test]
    public async Task Evaluate_NativeCommandStreamsOutputAndPublishesExitCode()
    {
        var session = new EvaluationSession();

        var result = Compilation.CreateScript("dotnet --version\n$LASTEXITCODE").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(0L);
        await Assert.That(result.Output).Count().IsEqualTo(2);
        await Assert.That(result.Output[0]).IsTypeOf<string>();
        await Assert.That(result.Output[1]).IsEqualTo(0L);
    }

    [Test]
    public async Task Evaluate_DownstreamEarlyStopDisposesNativeProducer()
    {
        var session = new EvaluationSession();
        session.RegisterCommand("Select-First", context => new CommandResult(
            context.PipelineInput.Take(1), []));

        var result = Compilation.CreateScript("dotnet --info | Select-First").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsTypeOf<string>();
        await Assert.That(((string)result.Value!).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Evaluate_AsyncManagedNativePipelineDrainsStdinStdoutAndStderrConcurrently()
    {
        const int count = 128;
        var session = new EvaluationSession { PipelineCapacity = 4 };
        session.RegisterAsyncCommand("Get-Lines", _ =>
            ValueTask.FromResult(AsyncCommandResult.FromOutput(GenerateAsync(count))));
        const string source = """
            Get-Lines | pwsh -NoLogo -NoProfile -NonInteractive -Command '$input | ForEach-Object { $_; [Console]::Error.WriteLine("err-$_") }'
            $LASTEXITCODE
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).Count().IsEqualTo(count + 1);
        await Assert.That(result.Output[0]).IsEqualTo("0");
        await Assert.That(result.Output[count - 1]).IsEqualTo("127");
        await Assert.That(result.Output[count]).IsEqualTo(0L);
        await Assert.That(result.ErrorOutput).Count().IsEqualTo(count);
        await Assert.That(result.ErrorOutput[0]).IsEqualTo("err-0");
        await Assert.That(result.ErrorOutput[^1]).IsEqualTo("err-127");
        await Assert.That(session.LastPipelineMetrics).IsNotNull();
        await Assert.That(session.LastPipelineMetrics!.MaximumBufferedRecords).IsLessThanOrEqualTo(4);
        await Assert.That(session.LastPipelineMetrics.LiveStages).IsEqualTo(0);
    }

    [Test]
    public async Task Evaluate_RegisteredCommandBindsNamedPrefixAndSwitchParameters()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Invoke-Test",
            context => CommandResult.FromOutput(
                $"{context.BoundParameters["$Name"]}:{context.BoundParameters["$Force"]}"),
            TypeSymbol.String,
            parameters:
            [
                new CommandParameter("Name", TypeSymbol.String, Position: 0),
                new CommandParameter("Force", TypeSymbol.Switch, Position: 1),
            ]);

        var result = Compilation.CreateScript("Invoke-Test -Fo -Name value").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("value:True");
    }

    [Test]
    public async Task Evaluate_RegisteredCommandMapsPositionalParameters()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Get-Greeting",
            context => CommandResult.FromOutput($"hello {context.BoundParameters["$Name"]}"),
            TypeSymbol.String,
            parameters: [new CommandParameter("Name", TypeSymbol.String, Position: 0)]);

        var result = Compilation.CreateScript("Get-Greeting world").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("hello world");
    }

    [Test]
    public async Task Evaluate_RegisteredCommandReportsUnknownAndMissingParameters()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Get-Greeting",
            _ => CommandResult.FromOutput("unused"),
            parameters: [new CommandParameter("Name", TypeSymbol.String, Position: 0)]);

        var unknown = Compilation.CreateScript("Get-Greeting -Missing value").Evaluate(session);
        var missing = Compilation.CreateScript("Get-Greeting -Name").Evaluate(session);

        await Assert.That(unknown.Succeeded).IsFalse();
        await Assert.That(unknown.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("no parameter named", StringComparison.Ordinal))).IsTrue();
        await Assert.That(missing.Succeeded).IsFalse();
        await Assert.That(missing.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("requires an argument", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_RegisteredCommandRejectsAmbiguousAndNamedOnlyPositionalArguments()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Get-Greeting",
            _ => CommandResult.FromOutput("unused"),
            parameters:
            [
                new CommandParameter("Name", TypeSymbol.String),
                new CommandParameter("Number", TypeSymbol.Int),
            ]);

        var ambiguous = Compilation.CreateScript("Get-Greeting -N value").Evaluate(session);
        var positional = Compilation.CreateScript("Get-Greeting value").Evaluate(session);

        await Assert.That(ambiguous.Succeeded).IsFalse();
        await Assert.That(ambiguous.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("ambiguous", StringComparison.Ordinal))).IsTrue();
        await Assert.That(positional.Succeeded).IsFalse();
        await Assert.That(positional.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("too many positional", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task RegisterCommand_RejectsDuplicateParameterMetadata()
    {
        var session = new EvaluationSession();
        var duplicateNameRejected = false;
        var duplicatePositionRejected = false;

        try
        {
            session.RegisterCommand("Test-Name", _ => CommandResult.FromOutput(), parameters:
            [
                new CommandParameter("Name", TypeSymbol.String),
                new CommandParameter("name", TypeSymbol.String),
            ]);
        }
        catch (ArgumentException)
        {
            duplicateNameRejected = true;
        }

        try
        {
            session.RegisterCommand("Test-Position", _ => CommandResult.FromOutput(), parameters:
            [
                new CommandParameter("First", TypeSymbol.String, Position: 0),
                new CommandParameter("Second", TypeSymbol.String, Position: 0),
            ]);
        }
        catch (ArgumentException)
        {
            duplicatePositionRejected = true;
        }

        await Assert.That(duplicateNameRejected).IsTrue();
        await Assert.That(duplicatePositionRejected).IsTrue();
    }

    [Test]
    public async Task Evaluate_RegisteredCommandBindsAliasesAndMandatoryParameters()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Invoke-Alias",
            context => CommandResult.FromOutput(
                $"{context.BoundParameters["$Name"]}:{context.BoundParameters["$Force"]}"),
            TypeSymbol.String,
            parameters:
            [
                new CommandParameter(
                    "Name", TypeSymbol.String, Mandatory: true, Aliases: ["Label"]),
                new CommandParameter("Force", TypeSymbol.Switch, Aliases: ["ReallyForce"]),
            ]);

        var result = Compilation.CreateScript("Invoke-Alias -Lab value -Re").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("value:True");
    }

    [Test]
    public async Task Evaluate_RegisteredCommandReportsMissingMandatoryParameterBeforeHandler()
    {
        var invoked = false;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Invoke-Alias",
            _ =>
            {
                invoked = true;
                return CommandResult.FromOutput("unexpected");
            },
            parameters: [new CommandParameter("Name", TypeSymbol.String, Mandatory: true)]);

        var result = Compilation.CreateScript("Invoke-Alias").Evaluate(session);

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(result.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Missing mandatory parameter '$Name'", StringComparison.Ordinal))).IsTrue();
        await Assert.That(invoked).IsFalse();
    }

    [Test]
    public async Task RegisterCommand_RejectsAliasConflicts()
    {
        var session = new EvaluationSession();
        var rejected = false;

        try
        {
            session.RegisterCommand(
                "Invoke-Alias",
                _ => CommandResult.FromOutput(),
                parameters:
                [
                    new CommandParameter("Name", TypeSymbol.String, Aliases: ["Value"]),
                    new CommandParameter("Value", TypeSymbol.String),
                ]);
        }
        catch (ArgumentException)
        {
            rejected = true;
        }

        await Assert.That(rejected).IsTrue();
    }

    [Test]
    public async Task Evaluate_RegisteredCommandConvertsTypedScalarArrayAndEnumParameters()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Convert-Test",
            context =>
            {
                var count = (long)context.BoundParameters["$Count"]!;
                var enabled = (bool)context.BoundParameters["$Enabled"]!;
                var names = (string[])context.BoundParameters["$Names"]!;
                var mode = (CommandTestMode)context.BoundParameters["$Mode"]!;
                var path = (FileInfo)context.BoundParameters["$Path"]!;
                var optional = context.BoundParameters["$Optional"];
                return CommandResult.FromOutput(
                    $"{count}:{enabled}:{string.Join('|', names)}:{mode}:{path.Name}:{optional is null}");
            },
            TypeSymbol.String,
            parameters:
            [
                new CommandParameter("Count", TypeSymbol.Int, Position: 0),
                new CommandParameter("Enabled", TypeSymbol.Bool),
                new CommandParameter("Names", TypeSymbol.StringArray),
                new CommandParameter("Mode", new TypeSymbol(nameof(CommandTestMode), typeof(CommandTestMode))),
                new CommandParameter("Path", TypeSymbol.FileInfo),
                new CommandParameter("Optional", new TypeSymbol("nullable-int", typeof(long?))),
            ]);

        var result = Compilation.CreateScript(
            "Convert-Test '42' -Enabled '' -Names @('first', 2) -Mode fast " +
            "-Path sample.txt -Optional $null").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("42:False:first|2:Fast:sample.txt:True");
    }

    [Test]
    public async Task Evaluate_RegisteredCommandConversionFailureDoesNotInvokeHandler()
    {
        var invoked = false;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Convert-Test",
            _ =>
            {
                invoked = true;
                return CommandResult.FromOutput("unexpected");
            },
            parameters: [new CommandParameter("Count", TypeSymbol.Int, Position: 0)]);

        var result = Compilation.CreateScript("Convert-Test nope").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Any(error =>
            error.Contains("Cannot convert value 'nope'", StringComparison.Ordinal))).IsTrue();
        await Assert.That(invoked).IsFalse();
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackUsesRegisteredCommandConversion()
    {
        long observed = 0;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Convert-Test",
            context =>
            {
                observed = (long)context.BoundParameters["$Count"]!;
                return CommandResult.FromOutput(observed);
            },
            TypeSymbol.Int,
            parameters: [new CommandParameter("Count", TypeSymbol.Int, Position: 0)]);

        var result = Compilation.CreateScript("trap { }; Convert-Test '7'")
            .Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(observed).IsEqualTo(7L);
    }

    [Test]
    public async Task Evaluate_UserFunctionsConvertTypedArgumentsThroughBytecode()
    {
        const string source = """
            function Convert-Int([int]$value) { return $value + 1 }
            function Convert-Double([double]$value) { return $value }
            function Convert-Array([string[]]$value) { return $value[1] }
            function Convert-Enum([Pwr.Language.Tests.FunctionTestMode]$value) { return $value.ToString() }
            function Convert-Path([FileInfo]$value) { return $value.Name }
            function Convert-Bool([bool]$value) {
                if ($value) { return 1 }
                return 0
            }
            Convert-Int '41'
            Convert-Double '1.5'
            Convert-Array @(1, 2)
            Convert-Enum fast
            Convert-Path sample.txt
            Convert-Bool ''
            Convert-Int $null
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)42L, 1.5d, "2", "Fast", "sample.txt", 0L, 1L]);
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackConvertsTypedFunctionArguments()
    {
        const string source = """
            function Convert-Int([int]$value) {
                trap { }
                return $value + 1
            }
            Convert-Int '41'
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_FunctionConversionFailureDoesNotExecuteFunctionBody()
    {
        var invoked = false;
        var session = new EvaluationSession();
        session.RegisterCommand("Mark-Invoked", _ =>
        {
            invoked = true;
            return CommandResult.FromOutput();
        });
        const string source = """
            function Invoke-Typed([int]$value) {
                Mark-Invoked
                return $value
            }
            Invoke-Typed nope
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Any(error =>
            error.Contains("Cannot bind parameter '$value' for function 'Invoke-Typed'", StringComparison.Ordinal)))
            .IsTrue();
        await Assert.That(invoked).IsFalse();
    }

    [Test]
    public async Task Evaluate_TailCallsConvertArgumentsBeforeRebindingFrame()
    {
        const string source = """
            function Get-Count([int]$remaining, [int]$total) {
                if ($remaining -le 0) { return $total }
                $next = $remaining - 1
                $sum = $total + 1
                $nextText = $next.ToString()
                $sumText = $sum.ToString()
                return Get-Count -Total $sumText -Remaining $nextText
            }
            Get-Count '10000' '0'
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(10000L);
    }

    [Test]
    public async Task Evaluate_PersistedFunctionConvertsArgumentsInLaterSubmission()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript(
            "function Convert-Int([int]$value) { return $value + 1 }").Evaluate(session);

        var call = Compilation.CreateScript("Convert-Int '41'").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(call.Diagnostics).IsEmpty();
        await Assert.That(call.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(call.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_UserFunctionBindsAliasToMandatoryParameter()
    {
        const string source = """
            function Get-Label {
                param([Parameter(Mandatory = $true)][Alias('Label', 'L')][string]$Name)
                return $Name
            }
            Get-Label -Lab value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo("value");
    }

    [Test]
    public async Task Evaluate_UserFunctionReportsMissingMandatoryParameter()
    {
        const string source = """
            function Get-Label {
                param(
                    [Parameter(Mandatory = $true)][string]$Name,
                    [string]$Other)
                return $Name
            }
            Get-Label -Other value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(result.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Missing mandatory parameter '$Name'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackBindsFunctionAlias()
    {
        const string source = """
            function Get-Label {
                param([Parameter(Mandatory = $true)][Alias('Label')][string]$Name)
                trap { }
                return $Name
            }
            Get-Label -Lab value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo("value");
    }

    [Test]
    public async Task Evaluate_PersistedFunctionRetainsAliasesAndMandatoryMetadata()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript("""
            function Get-Label {
                param(
                    [Parameter(Mandatory = $true)][Alias('Label')][string]$Name,
                    [string]$Other)
                return $Name
            }
            """).Evaluate(session);

        var aliasCall = Compilation.CreateScript("Get-Label -Lab value").Evaluate(session);
        var missingCall = Compilation.CreateScript("Get-Label -Other value").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(aliasCall.Diagnostics).IsEmpty();
        await Assert.That(aliasCall.Value).IsEqualTo("value");
        await Assert.That(missingCall.Succeeded).IsFalse();
        await Assert.That(missingCall.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Missing mandatory parameter '$Name'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_TailCallBindsParameterAlias()
    {
        const string source = """
            function Get-Count {
                param(
                    [Parameter(Mandatory = $true)][Alias('Left')][int]$Remaining,
                    [Parameter(Mandatory = $true)][Alias('Result')][int]$Total)
                if ($Remaining -le 0) { return $Total }
                $next = $Remaining - 1
                $sum = $Total + 1
                return Get-Count -Result $sum -Left $next
            }
            Get-Count -Left 10000 -Result 0
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(10000L);
    }

    [Test]
    public async Task Evaluate_FunctionReportsAliasConflictsAndAmbiguousPrefixes()
    {
        var conflict = Compilation.CreateScript("""
            function Invoke-Conflict(
                [Alias('Second')][string]$First,
                [string]$Second) { return $First }
            """).Evaluate();
        var ambiguous = Compilation.CreateScript("""
            function Invoke-Ambiguous(
                [Alias('Label')][string]$Name,
                [Alias('Length')][string]$Number) { return $Name }
            Invoke-Ambiguous -L value
            """).Evaluate();

        await Assert.That(conflict.Succeeded).IsFalse();
        await Assert.That(conflict.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("alias 'Second' conflicts", StringComparison.Ordinal))).IsTrue();
        await Assert.That(ambiguous.Succeeded).IsFalse();
        await Assert.That(ambiguous.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("ambiguous", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_ExactAliasWinsOverLongerAliasPrefix()
    {
        const string source = """
            function Select-Alias(
                [Alias('L')][string]$First,
                [Alias('Length')][string]$Second) { return $First }
            Select-Alias -L exact -Length other
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("exact");
    }

    [Test]
    public async Task Evaluate_UserFunctionSelectsCompatibleParameterSetsInBytecode()
    {
        const string source = """
            function Select-Target {
                [CmdletBinding(DefaultParameterSetName = 'ByName')]
                param(
                    [Parameter(ParameterSetName = 'ByName', Mandatory = $true)][string]$Name,
                    [Parameter(ParameterSetName = 'ById', Mandatory = $true)][int]$Id,
                    [Parameter()][switch]$Force)
                if ($Name) { return $Name }
                return $Id
            }
            Select-Target -Id 42 -Force
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_UserFunctionUsesDefaultSetForSetSpecificMandatoryCheck()
    {
        const string source = """
            function Select-Target {
                [CmdletBinding(DefaultParameterSetName = 'ByName')]
                param(
                    [Parameter(ParameterSetName = 'ByName', Mandatory = $true)][string]$Name,
                    [Parameter(ParameterSetName = 'ById')][int]$Id,
                    [Parameter()][switch]$Force)
                return $Name
            }
            Select-Target -Force
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(result.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Missing mandatory parameter '$Name'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_UserFunctionAllowsAnUndeclaredDefaultParameterSetLikePwsh()
    {
        const string source = """
            function Select-Target {
                [CmdletBinding(DefaultParameterSetName = 'Fallback')]
                param(
                    [Parameter(ParameterSetName = 'ByName')][string]$Name,
                    [Parameter(ParameterSetName = 'ById')][int]$Id)
                return 42
            }
            Select-Target
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_UserFunctionRejectsNoMatchAndAmbiguousParameterSets()
    {
        var noMatch = Compilation.CreateScript("""
            function Select-Target {
                param(
                    [Parameter(ParameterSetName = 'ByName')][string]$Name,
                    [Parameter(ParameterSetName = 'ById')][int]$Id)
                return 'invoked'
            }
            Select-Target -Name alpha -Id 42
            """).Evaluate();
        var ambiguous = Compilation.CreateScript("""
            function Select-Target {
                param(
                    [Parameter(ParameterSetName = 'ByName')][string]$Name,
                    [Parameter(ParameterSetName = 'ById')][int]$Id,
                    [Parameter()][switch]$Force)
                return 'invoked'
            }
            Select-Target -Force
            """).Evaluate();

        await Assert.That(noMatch.Succeeded).IsFalse();
        await Assert.That(noMatch.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("do not match any parameter set", StringComparison.Ordinal))).IsTrue();
        await Assert.That(ambiguous.Succeeded).IsFalse();
        await Assert.That(ambiguous.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Parameter set cannot be resolved", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackSelectsFunctionParameterSet()
    {
        const string source = """
            function Select-Target {
                param(
                    [Parameter(ParameterSetName = 'ByName', Mandatory = $true)][string]$Name,
                    [Parameter(ParameterSetName = 'ById', Mandatory = $true)][int]$Id)
                trap { }
                return $Id
            }
            Select-Target -Id 42
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_PersistedFunctionRetainsParameterSetMetadata()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript("""
            function Select-Target {
                [CmdletBinding(DefaultParameterSetName = 'ByName')]
                param(
                    [Parameter(ParameterSetName = 'ByName', Mandatory = $true)][string]$Name,
                    [Parameter(ParameterSetName = 'ById', Mandatory = $true)][int]$Id,
                    [Parameter()][switch]$Force)
                return $Id
            }
            """).Evaluate(session);

        var selected = Compilation.CreateScript("Select-Target -Id 42").Evaluate(session);
        var defaultMissing = Compilation.CreateScript("Select-Target -Force").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(selected.Diagnostics).IsEmpty();
        await Assert.That(selected.Value).IsEqualTo(42L);
        await Assert.That(defaultMissing.Succeeded).IsFalse();
        await Assert.That(defaultMissing.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Missing mandatory parameter '$Name'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_TailCallRebindsParameterSetArguments()
    {
        const string source = """
            function Invoke-Loop {
                param(
                    [Parameter(ParameterSetName = 'Left')][switch]$Left,
                    [Parameter(ParameterSetName = 'Right')][switch]$Right,
                    [Parameter(Mandatory = $true)][int]$Remaining,
                    [Parameter(Mandatory = $true)][int]$Total)
                if ($Remaining -le 0) { return $Total }
                if ($Left) {
                    return Invoke-Loop -Right -Remaining ($Remaining - 1) -Total ($Total + 1)
                }
                return Invoke-Loop -Left -Remaining ($Remaining - 1) -Total ($Total + 1)
            }
            Invoke-Loop -Left -Remaining 10000 -Total 0
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo(10000L);
    }

    [Test]
    public async Task Evaluate_RegisteredCommandSelectsAndExposesParameterSet()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Select-Target",
            context => CommandResult.FromOutput(
                $"{context.ParameterSetName}:{context.BoundParameters["$Id"]}"),
            TypeSymbol.String,
            parameters:
            [
                new CommandParameter("Name", TypeSymbol.String, ParameterSets:
                    [new CommandParameterSet("ByName", Mandatory: true)]),
                new CommandParameter("Id", TypeSymbol.Int, ParameterSets:
                    [new CommandParameterSet("ById", Mandatory: true)]),
                new CommandParameter("Force", TypeSymbol.Switch),
            ],
            defaultParameterSetName: "ByName");

        var result = Compilation.CreateScript("Select-Target -Id 42").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("ById:42");
    }

    [Test]
    public async Task Evaluate_RegisteredCommandRejectsIncompatibleParameterSetsBeforeHandler()
    {
        var invoked = false;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Select-Target",
            _ =>
            {
                invoked = true;
                return CommandResult.FromOutput("unexpected");
            },
            parameters:
            [
                new CommandParameter("Name", TypeSymbol.String, ParameterSets:
                    [new CommandParameterSet("ByName")]),
                new CommandParameter("Id", TypeSymbol.Int, ParameterSets:
                    [new CommandParameterSet("ById")]),
            ]);

        var result = Compilation.CreateScript("Select-Target -Name alpha -Id 42").Evaluate(session);

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(result.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("do not match any parameter set", StringComparison.Ordinal))).IsTrue();
        await Assert.That(invoked).IsFalse();
    }

    [Test]
    public async Task RegisterCommand_RejectsInvalidParameterSetMetadata()
    {
        var session = new EvaluationSession();
        var duplicateRejected = false;
        var defaultRejected = false;
        try
        {
            session.RegisterCommand(
                "Select-Duplicate",
                _ => CommandResult.FromOutput(),
                parameters:
                [
                    new CommandParameter("Name", TypeSymbol.String, ParameterSets:
                    [
                        new CommandParameterSet("ByName"),
                        new CommandParameterSet("byname"),
                    ]),
                ]);
        }
        catch (ArgumentException)
        {
            duplicateRejected = true;
        }
        try
        {
            session.RegisterCommand(
                "Select-Default",
                _ => CommandResult.FromOutput(),
                parameters:
                [
                    new CommandParameter("Name", TypeSymbol.String, ParameterSets:
                        [new CommandParameterSet("ByName")]),
                ],
                defaultParameterSetName: " ");
        }
        catch (ArgumentException)
        {
            defaultRejected = true;
        }

        await Assert.That(duplicateRejected).IsTrue();
        await Assert.That(defaultRejected).IsTrue();
    }

    private enum CommandTestMode
    {
        Slow,
        Fast,
    }

    private sealed record PipelineRecord(string Label, string Count);

    private static IEnumerable<object?> GetLazyValues()
    {
        yield return 1L;
        throw new InvalidOperationException("The downstream stage should stop after the first value.");
    }

    private static async IAsyncEnumerable<object?> GenerateAsync(
        int count,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return (long)index;
            await Task.Yield();
        }
    }

    private static async IAsyncEnumerable<object?> GenerateUntilDisposed(
        TaskCompletionSource disposed,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            long value = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return value++;
                await Task.Yield();
            }
        }
        finally
        {
            disposed.TrySetResult();
        }
    }

    private static async IAsyncEnumerable<object?> GenerateGated(
        int count,
        SemaphoreSlim release,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var index = 0; index < count; index++)
        {
            await release.WaitAsync(cancellationToken);
            yield return (long)index;
        }
    }

    private static async IAsyncEnumerable<object?> GeneratePastCapacity(
        int capacity,
        TaskCompletionSource writerBlocked,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var index = 0; ; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index == capacity + 1) writerBlocked.TrySetResult();
            yield return (long)index;
            await Task.Yield();
        }
    }

    private static async IAsyncEnumerable<object?> WaitForCancellation(
        TaskCompletionSource started,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        started.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        yield break;
    }

    private static async IAsyncEnumerable<object?> GenerateAsyncResult(long value)
    {
        yield return value;
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static async IAsyncEnumerable<object?> GenerateThenThrow(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        yield return 1L;
        await Task.Yield();
        throw new InvalidOperationException("source-failed");
    }

    [Test]
    public async Task Evaluate_StructuredControlFlow_ExecutesThroughBytecode()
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
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
    }

    [Test]
    public async Task Evaluate_TryCatchFinallyRunsThroughBytecode()
    {
        const string source = """
            try {
                'try'
                throw 'failure'
            } catch {
                'catch'
            } finally {
                'finally'
            }
            'after'
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"try", "catch", "finally", "after"]);
        await Assert.That(result.ErrorOutput).IsEmpty();
    }

    [Test]
    public async Task Evaluate_TypedCatchSelectsPowerShellExceptionTypeInBytecode()
    {
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Get-Exception",
            _ => CommandResult.FromOutput(new ArgumentException("bad")),
            TypeSymbol.Any);
        const string source = """
            try { throw 'failure' }
            catch [System.Int64] { 'integer' }
            catch [System.String] { 'string' }
            catch [System.Exception] { 'exception' }
            try { throw (Get-Exception) }
            catch [System.ArgumentException] { 'argument' }
            catch [System.Exception] { 'base-exception' }
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo("argument");
        await Assert.That(result.Output).IsEquivalentTo([(object?)"exception", "argument"]);
    }

    [Test]
    public async Task Evaluate_ReturnRunsNestedFinallyBlocksInBytecode()
    {
        var marks = new List<long>();
        var session = new EvaluationSession();
        session.RegisterCommand("Mark", context =>
        {
            marks.Add((long)context.Arguments[0]!);
            return CommandResult.FromOutput();
        });
        const string source = """
            function Get-Answer {
                try { return 42 }
                finally {
                    try { Mark 1 }
                    finally { Mark 2 }
                }
            }
            Get-Answer
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(42L);
        await Assert.That(marks).IsEquivalentTo([1L, 2L]);
    }

    [Test]
    public async Task Evaluate_BreakAndContinueRunFinallyInBytecode()
    {
        const string source = """
            $value = 0
            foreach ($item in @(1, 2, 3)) {
                try {
                    if ($item -eq 1) { continue }
                    if ($item -eq 2) { break }
                } finally {
                    $value = $value + 10
                }
            }
            $value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(20L);
    }

    [Test]
    public async Task Evaluate_RethrowRunsFinallyAndReportsError()
    {
        const string source = """
            try {
                try { throw 'failure' }
                catch { 'caught'; throw }
                finally { 'inner-finally' }
            } finally { 'outer-finally' }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"caught", "inner-finally", "outer-finally"]);
        await Assert.That(result.ErrorOutput).IsEquivalentTo(["failure"]);
    }

    [Test]
    public async Task Evaluate_TryFallbackHandlesTypedCatchAndFinally()
    {
        var session = new EvaluationSession();
        const string source = """
            trap { }
            try { throw 'failure' }
            catch [System.Exception] { 'caught' }
            finally { $done = $true }
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo("caught");
        await Assert.That(result.ErrorOutput).IsEmpty();
        var cleanup = Compilation.CreateScript("$done").Evaluate(session);
        await Assert.That((bool)cleanup.Value!).IsTrue();
    }

    [Test]
    public async Task Evaluate_RuntimeFailuresSelectTypedCatchesAndExposeErrorRecords()
    {
        const string source = """
            try { 1 / 0 }
            catch [System.DivideByZeroException] {
                $_.Exception.GetType().Name
                $PSItem.FullyQualifiedErrorId
                $_.Category
            }
            try { [int]'not-an-integer' }
            catch [System.InvalidCastException] { $_.Exception.GetType().Name }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"DivideByZeroException", "DivideByZeroException",
                RuntimeErrorCategory.InvalidOperation, "InvalidCastException"]);
        await Assert.That(result.ErrorOutput).IsEmpty();
    }

    [Test]
    public async Task Evaluate_HostRuntimeAndBindingFailuresAreCatchable()
    {
        var invoked = false;
        var session = new EvaluationSession();
        session.RegisterCommand("Invoke-Failure", _ =>
            throw new InvalidOperationException("host failed"));
        session.RegisterCommand(
            "Set-Count",
            _ =>
            {
                invoked = true;
                return CommandResult.FromOutput();
            },
            parameters: [new CommandParameter("Count", TypeSymbol.Int, Position: 0, Mandatory: true)]);
        const string source = """
            try { Invoke-Failure }
            catch [System.InvalidOperationException] { $_.FullyQualifiedErrorId }
            try { Set-Count nope }
            catch [System.ArgumentException] { $_.FullyQualifiedErrorId }
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"InvalidOperationException", "ParameterBindingException"]);
        await Assert.That(invoked).IsFalse();
        await Assert.That(result.ErrorOutput).IsEmpty();
    }

    [Test]
    public async Task Evaluate_RethrowPreservesTheErrorRecordAndUpdatesErrorHistory()
    {
        var observed = new List<object?>();
        var thrown = new ArgumentException("original");
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Get-Exception",
            _ => CommandResult.FromOutput(thrown),
            TypeSymbol.Any);
        session.RegisterCommand(
            "Save-Error",
            context =>
            {
                observed.Add(context.Arguments[0]);
                return CommandResult.FromOutput();
            },
            parameters: [new CommandParameter("Value", TypeSymbol.Any, Position: 0, Mandatory: true)]);
        const string source = """
            try {
                try { throw (Get-Exception) }
                catch [System.ArgumentException] { Save-Error $_; throw }
            }
            catch [System.ArgumentException] { Save-Error $Error[0] }
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.ErrorOutput).IsEmpty();
        await Assert.That(observed).Count().IsEqualTo(2);
        await Assert.That(ReferenceEquals(observed[0], observed[1])).IsTrue();
        await Assert.That(ReferenceEquals(((RuntimeErrorRecord)observed[0]!).Exception, thrown)).IsTrue();
    }

    [Test]
    public async Task Evaluate_StatementTerminatingRuntimeFailureContinuesAtNextStatement()
    {
        const string source = """
            'before'
            1 / 0
            'after'
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).IsEquivalentTo([(object?)"before", "after"]);
        await Assert.That(result.ErrorOutput).Count().IsEqualTo(1);
        await Assert.That(result.ErrorRecords).Count().IsEqualTo(1);
        await Assert.That(result.ErrorRecords[0].Exception).IsTypeOf<DivideByZeroException>();
    }

    [Test]
    public async Task Evaluate_ExplicitThrowTerminatesScriptAfterFinally()
    {
        const string source = """
            try { throw 'stop' } finally { 'finally' }
            'unreachable'
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).IsEquivalentTo([(object?)"finally"]);
        await Assert.That(result.ErrorOutput).IsEquivalentTo(["stop"]);
        await Assert.That(result.ErrorRecords[0].Category)
            .IsEqualTo(RuntimeErrorCategory.OperationStopped);
    }

    [Test]
    public async Task Evaluate_WriteErrorOnlyEntersCatchWhenEscalated()
    {
        const string source = """
            try { Write-Error ordinary; 'continued' } catch { 'wrong-catch' }
            try { Write-Error stopped -ErrorAction Stop; 'unreachable' }
            catch { $_.FullyQualifiedErrorId }
            $ErrorActionPreference = 'Stop'
            try { Write-Error preferred }
            catch { $_.FullyQualifiedErrorId }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"continued", "WriteErrorException", "WriteErrorException"]);
        await Assert.That(result.ErrorOutput).IsEquivalentTo(["ordinary"]);
        await Assert.That(result.ErrorRecords).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Evaluate_ErrorHistoryPersistsNewestFirstAndIsBounded()
    {
        var session = new EvaluationSession();
        for (var index = 0; index < 260; index++)
        {
            _ = Compilation.CreateScript($"Write-Error error-{index}").Evaluate(session);
        }

        var result = Compilation.CreateScript("$Error").Evaluate(session);
        var history = (object?[])result.Value!;

        await Assert.That(history).Count().IsEqualTo(256);
        await Assert.That(((RuntimeErrorRecord)history[0]!).Message).IsEqualTo("error-259");
        await Assert.That(((RuntimeErrorRecord)history[^1]!).Message).IsEqualTo("error-4");
    }

    [Test]
    public async Task Evaluate_RuntimeFailureFallbackHasCatchAndFinallyParity()
    {
        const string source = """
            trap { }
            try { 1 / 0 }
            catch [System.DivideByZeroException] { $_.FullyQualifiedErrorId }
            finally { $fallbackDone = $true }
            """;
        var session = new EvaluationSession();

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo("DivideByZeroException");
        await Assert.That(result.ErrorOutput).IsEmpty();
        await Assert.That((bool)Compilation.CreateScript("$fallbackDone").Evaluate(session).Value!)
            .IsTrue();
    }

    [Test]
    public async Task Evaluate_CancellationBypassesCatchButRunsFinally()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript(
                    "$caught = $false; $done = $false; try { while ($true) {} } catch { $caught = $true } finally { $done = $true }")
                .Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        session.CancellationToken = CancellationToken.None;
        var state = Compilation.CreateScript("@($caught, $done)").Evaluate(session);
        await Assert.That(wasCanceled).IsTrue();
        await Assert.That((object?[])state.Value!).IsEquivalentTo([(object?)false, true]);
    }

    [Test]
    public async Task Evaluate_CancellationRunsFinallyAndPersistsCleanup()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("$done = $false; try { while ($true) {} } finally { $done = $true }")
                .Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
        session.CancellationToken = CancellationToken.None;
        var cleanup = Compilation.CreateScript("$done").Evaluate(session);
        await Assert.That((bool)cleanup.Value!).IsTrue();
    }

    [Test]
    public async Task Evaluate_SwitchRunsEveryMatchingClauseInBytecode()
    {
        const string source = """
            switch ('a') {
                'a' { 'one' }
                'A' { 'two' }
                default { 'default' }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"one", "two"]);
    }

    [Test]
    public async Task Evaluate_SwitchProcessesCollectionsAndDefaultsPerItem()
    {
        const string source = """
            switch (@('a', 'x', 'b')) {
                'a' { 'A' }
                'b' { 'B' }
                default { $_ }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"A", "x", "B"]);
    }

    [Test]
    public async Task Evaluate_SwitchSupportsExactRegexWildcardAndCaseSensitivity()
    {
        const string source = """
            switch -Exact ('A') { 'a' { 'exact' } }
            switch -c ('A') { 'a' { 'wrong' } 'A' { 'case' } }
            switch -w ('abc') { 'a*' { 'star' } '?bc' { 'question' } }
            switch -r ('abc') { '^a' { 'start' } 'c$' { 'end' } }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"exact", "case", "star", "question", "start", "end"]);
    }

    [Test]
    public async Task Evaluate_SwitchBreakAndContinueControlCurrentInputSequence()
    {
        const string source = """
            switch (@('a', 'b')) {
                'a' { 'A1'; continue; 'A2' }
                'b' { 'B' }
                default { 'D' }
            }
            switch (@('a', 'b')) {
                'a' { 'C'; break }
                'b' { 'wrong' }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"A1", "B", "C"]);
    }

    [Test]
    public async Task Evaluate_LabeledSwitchAndOuterLoopTargetsPatchCorrectly()
    {
        const string source = """
            :scan switch (@(1, 2, 3)) {
                1 { 'one'; continue scan }
                2 { 'two'; break scan }
                3 { 'wrong' }
            }
            :outer for ($i = 0; $i -lt 3; $i++) {
                switch ($i) {
                    1 { continue outer }
                    default { $i }
                }
                9
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"one", "two", 0L, 9L, 2L, 9L]);
    }

    [Test]
    public async Task Evaluate_SwitchCurrentItemIsScopedAndNestsCorrectly()
    {
        const string source = """
            $_ = 'before'
            switch ('outer') {
                default {
                    switch ('inner') { default { $PSItem } }
                    $_
                }
            }
            $_
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"inner", "outer", "before"]);
    }

    [Test]
    public async Task Evaluate_SwitchPredicateScriptblockRunsInBytecode()
    {
        const string source = """
            switch (@('a', 'b')) {
                { $_ -eq 'b' } { 'match' }
                default { $_ }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"a", "match"]);
    }

    [Test]
    public async Task Evaluate_PredicateBareMutationsAreSilentAndScoped()
    {
        const string source = """
            $count = 0
            switch (1, 2) {
                { $local = $_; $local++; $count += 1; ++$local; $_ -eq 2 } { 'match' }
                default { "default:$($_):$count" }
            }
            $count
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"default:$($_):$count", "match", 0L]);
    }

    [Test]
    public async Task Evaluate_ParenthesizedPredicateMutationExplicitlyProducesOutput()
    {
        const string source = """
            $count = 0
            switch (1) { { $local = $_; ($local++); $false } { 'wrong' } default { 'default' } }
            $count
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"wrong", 0L]);
    }

    [Test]
    public async Task Evaluate_InterpreterPredicateBareMutationIsSilentAndScoped()
    {
        const string source = """
            $count = 0
            trap { }
            switch (1) { { $count++; $false } { 'wrong' } default { 'default' } }
            $count
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo(0L);
    }

    [Test]
    public async Task Evaluate_InterpreterPredicateMatchesBytecodeCollectionBehavior()
    {
        const string source = """
            trap { }
            $result = 0
            switch (1, 2) {
                { $_ -eq 2 } { $result = 42 }
                default { $result += 1 }
            }
            $result
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_PredicateTruthMatchesPowerShellCollectionRules()
    {
        const string source = """
            switch (1) { { $null } { 'wrong-null' } default { 'null' } }
            switch (1) { { '' } { 'wrong-empty' } default { 'empty' } }
            switch (1) { { 0 } { 'wrong-zero' } default { 'zero' } }
            switch (1) { { @() } { 'wrong-empty-array' } default { 'empty-array' } }
            switch (1) { { @($false) } { 'wrong-single' } default { 'single-false' } }
            switch (1) { { $false; $false } { 'multiple-false' } default { 'wrong-multiple' } }
            switch (1) { { return $false } { 'wrong-return' } default { 'return-false' } }
            switch (1) { { 'before'; return $false; 'after' } { 'output-return' } default { 'wrong-output' } }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo(
            [(object?)"null", "empty", "zero", "empty-array", "single-false",
                "multiple-false", "return-false", "output-return"]);
    }

    [Test]
    public async Task Evaluate_PredicateOptionsAndNestedSwitchRestoreAutomaticItem()
    {
        const string source = """
            switch -Regex ('outer') {
                { switch ('inner') { { $_ -eq 'inner' } { $null } }; $_ -eq 'outer' } { $_ }
                '^out' { 'regex' }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"outer", "regex"]);
    }

    [Test]
    public async Task Evaluate_PredicateCancellationRunsFinallyBypassesCatchAndCleansState()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        session.RegisterCommand("Cancel-Now", _ =>
        {
            cancellation.Cancel();
            return new CommandResult([], []);
        });
        _ = Compilation.CreateScript("$markers = @{}").Evaluate(session);
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("""
                $value = 10
                try {
                    switch (1) {
                        { try { Cancel-Now; while ($true) { } } finally { $markers.Add('finally', 1) } } { 'wrong' }
                    }
                } catch { $markers.Add('catch', 1) }
                """).Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        session.CancellationToken = CancellationToken.None;
        var reuse = Compilation.CreateScript("@($value, $markers['finally'], $markers['catch'])")
            .Evaluate(session);
        await Assert.That(wasCanceled).IsTrue();
        await Assert.That((object?[])reuse.Value!).IsEquivalentTo([(object?)10L, 1L, null]);
    }

    [Test]
    public async Task Evaluate_PredicateScopeIsRestoredAcrossSessionSubmissions()
    {
        var session = new EvaluationSession();
        _ = Compilation.CreateScript("$outer = 10").Evaluate(session);
        var predicate = Compilation.CreateScript("""
            switch (1, 2) { { $outer += 1; $_ = 99; $PSItem = 98; $false } { 'wrong' } default { $_ } }
            """).Evaluate(session);
        var persisted = Compilation.CreateScript("@($outer, $_, $PSItem)").Evaluate(session);

        await Assert.That(predicate.Diagnostics).IsEmpty();
        await Assert.That(predicate.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(predicate.Output).IsEquivalentTo([(object?)1L, 2L]);
        await Assert.That((object?[])persisted.Value!).IsEquivalentTo([(object?)10L, null, null]);
    }

    [Test]
    public async Task Evaluate_PredicateControlTransfersRunNestedFinallyInOrder()
    {
        var markers = new List<string>();
        var session = new EvaluationSession();
        session.RegisterCommand("Record-Marker", context =>
        {
            markers.Add((string)context.Arguments.Single()!);
            return new CommandResult([], []);
        });
        const string source = """
            :scan switch (1, 2, 3) {
                {
                    try {
                        try {
                            if ($_ -eq 1) { continue scan }
                            if ($_ -eq 2) { break scan }
                            $false
                        } finally { Record-Marker 'inner' }
                    } finally { Record-Marker 'outer' }
                } { 'wrong' }
                default { 'wrong-default' }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(markers).Count().IsEqualTo(4);
        await Assert.That(markers[0]).IsEqualTo("inner");
        await Assert.That(markers[1]).IsEqualTo("outer");
        await Assert.That(markers[2]).IsEqualTo("inner");
        await Assert.That(markers[3]).IsEqualTo("outer");
    }

    [Test]
    public async Task Evaluate_PredicateThrowReachesTypedCatchAndActionCanReturn()
    {
        const string source = """
            try {
                switch (1) { { throw 'predicate-failure' } { 'wrong' } }
            } catch [System.Exception] { 'caught' }
            function Get-PredicateResult {
                switch (1) { { $true } { return 'returned' } }
                return 'wrong'
            }
            Get-PredicateResult
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"caught", "returned"]);
    }

    [Test]
    public async Task Evaluate_PredicateSwitchPreservesOutputBeforeBreakAndLabeledContinue()
    {
        const string source = """
            :scan switch (@(1, 2, 3)) {
                { $_ -eq 1 } { 'one'; continue scan; 'wrong' }
                { $_ -eq 2 } { 'two'; break scan }
                default { $_ }
            }
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)"one", "two"]);
    }

    [Test]
    public async Task Evaluate_ReturnInsideSwitchExitsBytecodeFunction()
    {
        const string source = """
            function Get-Kind([int]$Value) {
                switch ($Value) {
                    1 { return 'one' }
                    default { return 'other' }
                }
            }
            Get-Kind 1
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo("one");
    }

    [Test]
    public async Task Evaluate_SwitchChecksCancellationBeforeFirstInput()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var session = new EvaluationSession { CancellationToken = cancellation.Token };
        var wasCanceled = false;

        try
        {
            _ = Compilation.CreateScript("switch (@(1, 2, 3)) { default { $_ } }").Evaluate(session);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }

        await Assert.That(wasCanceled).IsTrue();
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
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
    }

    [Test]
    public async Task Evaluate_BytecodeDefaultCanReferenceEarlierParameter()
    {
        const string source = """
            function Get-Value([int]$Base = 41, [int]$Value = $Base + 1) { return $Value }
            Get-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_InterpreterFallbackAppliesAndConvertsDefault()
    {
        const string source = """
            function Get-Value([int]$Base, [int]$Value = $Base + 1) {
                trap { }
                return $Value
            }
            Get-Value 41
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsEqualTo(42L);
    }

    [Test]
    public async Task Evaluate_MandatoryParameterDoesNotUseDeclaredDefault()
    {
        const string source = """
            function Get-Value {
                param([Parameter(Mandatory = $true)][int]$Value = 42)
                return $Value
            }
            Get-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Value).IsNull();
        await Assert.That(result.Diagnostics.Any(error => error.Message.Contains(
            "Missing mandatory parameter '$Value'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Evaluate_ValidationRunsAfterConversionButNotForDefault()
    {
        const string source = """
            function Convert-Value([ValidateSet(1, 2)][int]$Value = 9) { return $Value }
            Convert-Value -Value '01'
            Convert-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Output).IsEquivalentTo([(object?)1L, 9L]);
    }

    [Test]
    public async Task Evaluate_SupportedValidationAttributesRejectSuppliedValues()
    {
        const string source = """
            function Test-Value {
                param(
                    [ValidateNotNull()][object]$NotNull,
                    [ValidateNotNullOrEmpty()][string]$NotEmpty,
                    [ValidateRange(1, 5)][int]$Range,
                    [ValidateSet('fast', 'slow')][string]$Set,
                    [ValidatePattern('^[a-z]+$')][string]$Pattern,
                    [ValidateLength(2, 4)][string]$Length,
                    [ValidateCount(2, 3)][object[]]$Count)
                return 'invoked'
            }
            Test-Value $null ok 6 fast abc abc @(1, 2)
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Count).IsEqualTo(1);
        await Assert.That(result.ErrorOutput[0]).Contains("ValidateNotNull");
    }

    [Test]
    public async Task Evaluate_EachSupportedValidationAttributeRunsAtBinding()
    {
        var cases = new[]
        {
            ("[ValidateNotNull()][object]$Value", "$null", "ValidateNotNull"),
            ("[ValidateNotNullOrEmpty()][string]$Value", "''", "ValidateNotNullOrEmpty"),
            ("[ValidateRange(1, 5)][int]$Value", "9", "ValidateRange"),
            ("[ValidateSet('fast', 'slow')][string]$Value", "wrong", "ValidateSet"),
            ("[ValidatePattern('^[a-z]+$')][string]$Value", "'123'", "ValidatePattern"),
            ("[ValidateLength(2, 4)][string]$Value", "'x'", "ValidateLength"),
            ("[ValidateCount(2, 3)][object[]]$Value", "@(1)", "ValidateCount"),
            ("[ValidateNotNull()][object[]]$Value", "@(1, $null)", "ValidateNotNull"),
            ("[ValidateNotNullOrEmpty()][object[]]$Value", "@(1, '')", "ValidateNotNullOrEmpty"),
        };

        foreach (var (declaration, argument, validation) in cases)
        {
            var result = Compilation.CreateScript(
                $"function Test-Value({declaration}) {{ return 'invoked' }}; Test-Value {argument}")
                .Evaluate();

            await Assert.That(result.Diagnostics).IsEmpty();
            await Assert.That(result.Value).IsNull();
            await Assert.That(result.ErrorOutput.Single()).Contains(validation);
        }
    }

    [Test]
    public async Task Evaluate_AllSupportedValidationAttributesAcceptValidValues()
    {
        const string source = """
            function Test-Value {
                param(
                    [ValidateNotNull()][object]$NotNull,
                    [ValidateNotNullOrEmpty()][string]$NotEmpty,
                    [ValidateRange(1, 5)][int]$Range,
                    [ValidateSet('fast', 'slow')][string]$Set,
                    [ValidatePattern('^[a-z]+$')][string]$Pattern,
                    [ValidateLength(2, 4)][string]$Length,
                    [ValidateCount(2, 3)][object[]]$Count)
                return 'invoked'
            }
            Test-Value -NotNull ok -NotEmpty ok -Range 5 -Set FAST -Pattern abc -Length ab -Count @(1, 2)
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.ErrorOutput).IsEmpty();
        await Assert.That(result.Value).IsEqualTo("invoked");
    }

    [Test]
    public async Task Evaluate_PipelineValidationSkipsInvalidRecordsAndContinues()
    {
        const string source = """
            function Test-Value {
                param([Parameter(ValueFromPipeline = $true)][ValidateRange(1, 5)][int]$Value)
                return $Value
            }
            @(1, 9, 2) | Test-Value
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)1L, 2L]);
        await Assert.That(result.ErrorOutput.Single()).Contains("ValidateRange");
    }

    [Test]
    public async Task Evaluate_RegisteredPipelineCommandValidatesEachRecord()
    {
        var invocations = 0;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Test-Value",
            context =>
            {
                invocations++;
                return CommandResult.FromOutput(context.BoundParameters["$Value"]);
            },
            TypeSymbol.Int,
            parameters:
            [
                new CommandParameter(
                    "Value",
                    TypeSymbol.Int,
                    ValueFromPipeline: true,
                    Validations:
                    [new ParameterValidationMetadata(ParameterValidationKind.Range, [1L, 5L])]),
            ]);

        var result = Compilation.CreateScript("@(1, 9, 2) | Test-Value").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((object?[])result.Value!).IsEquivalentTo([(object?)1L, 2L]);
        await Assert.That(result.ErrorOutput.Single()).Contains("ValidateRange");
        await Assert.That(invocations).IsEqualTo(2);
    }

    [Test]
    public async Task Evaluate_ValidationFailurePreventsAnyDefaultExpressionFromRunning()
    {
        var defaultEvaluated = false;
        var session = new EvaluationSession();
        session.RegisterCommand("Get-Default", _ =>
        {
            defaultEvaluated = true;
            return CommandResult.FromOutput(1L);
        }, TypeSymbol.Int);
        const string source = """
            function Test-Value(
                [int]$Defaulted = (Get-Default),
                [ValidateRange(1, 2)][int]$Supplied) { return 'invoked' }
            Test-Value -Supplied 9
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Single()).Contains("ValidateRange");
        await Assert.That(defaultEvaluated).IsFalse();
    }

    [Test]
    public async Task Evaluate_InterpreterValidationFailurePreventsDefaultEvaluation()
    {
        var defaultEvaluated = false;
        var session = new EvaluationSession();
        session.RegisterCommand("Get-Default", _ =>
        {
            defaultEvaluated = true;
            return CommandResult.FromOutput(1L);
        }, TypeSymbol.Int);
        const string source = """
            function Test-Value(
                [int]$Defaulted = (Get-Default),
                [ValidateRange(1, 2)][int]$Supplied) {
                trap { }
                return 'invoked'
            }
            Test-Value -Supplied 9
            """;

        var result = Compilation.CreateScript(source).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.TreeInterpreter);
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Single()).Contains("ValidateRange");
        await Assert.That(defaultEvaluated).IsFalse();
    }

    [Test]
    public async Task Evaluate_TailCallReappliesDefaultsAndValidatesSuppliedArguments()
    {
        const string source = """
            function Invoke-Loop(
                [int]$Remaining,
                [int]$Total,
                [ValidateRange(1, 2)][int]$Step = 1) {
                if ($Remaining -le 0) { return $Total }
                return Invoke-Loop -Remaining ($Remaining - 1) -Total ($Total + $Step)
            }
            Invoke-Loop 10000 0
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(result.Value).IsEqualTo(10000L);
    }

    [Test]
    public async Task Evaluate_TailCallValidationFailureDoesNotEnterTargetBody()
    {
        const string source = """
            function Invoke-Loop(
                [int]$Remaining,
                [ValidateRange(1, 2)][int]$Step) {
                if ($Remaining -le 0) { return 'entered' }
                return Invoke-Loop -Remaining 0 -Step 9
            }
            Invoke-Loop -Remaining 1 -Step 1
            """;

        var result = Compilation.CreateScript(source).Evaluate();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.ErrorOutput.Single()).Contains("ValidateRange");
    }

    [Test]
    public async Task Evaluate_PersistedFunctionRetainsDefaultAndValidationMetadata()
    {
        var session = new EvaluationSession();
        var declaration = Compilation.CreateScript(
            "function Get-Value([ValidateRange(1, 5)][int]$Value = 4) { return $Value }")
            .Evaluate(session);

        var defaulted = Compilation.CreateScript("Get-Value").Evaluate(session);
        var invalid = Compilation.CreateScript("Get-Value 9").Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(defaulted.Value).IsEqualTo(4L);
        await Assert.That(invalid.Value).IsNull();
        await Assert.That(invalid.ErrorOutput.Single()).Contains("ValidateRange");
    }

    [Test]
    public async Task Evaluate_RuntimeSequenceWorksAcrossReplSubmissions()
    {
        var session = new EvaluationSession();
        const string declarations = """
            function Resolve-Record {
                [CmdletBinding(DefaultParameterSetName = 'ByCount')]
                param(
                    [Parameter(ParameterSetName = 'ByCount', Mandatory = $true, ValueFromPipelineByPropertyName = $true)]
                    [Alias('Count')]
                    [ValidateRange(1, 50)]
                    [int]$Value,
                    [Parameter(ParameterSetName = 'ByName', Mandatory = $true, ValueFromPipelineByPropertyName = $true)]
                    [Alias('Label')]
                    [ValidateSet('answer')]
                    [string]$Name,
                    [int]$Offset = 2)
                try {
                    switch ($Value) {
                        40 { return $Value + $Offset }
                        default { throw 'unexpected record' }
                    }
                } catch [System.Exception] {
                    return -1
                } finally { }
            }
            function Finish([int]$Value) { return $Value }
            """;
        const string callers = """
            function Forward {
                param(
                    [Parameter(Mandatory = $true)]
                    [Alias('Input')]
                    [ValidateRange(1, 50)]
                    [int]$Value,
                    [int]$Offset = 2)
                return Finish ($Value + $Offset)
            }
            @(@{ Count = '40' }) | Resolve-Record
            Forward -Inp '40'
            """;

        var declaration = Compilation.CreateScript(declarations).Evaluate(session);
        var call = Compilation.CreateScript(callers).Evaluate(session);

        await Assert.That(declaration.Diagnostics).IsEmpty();
        await Assert.That(declaration.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(call.Diagnostics).IsEmpty();
        await Assert.That(call.Engine).IsEqualTo(ExecutionEngine.Bytecode);
        await Assert.That(call.Output).IsEquivalentTo([(object?)42L, 42L]);
        await Assert.That(call.ErrorOutput).IsEmpty();
    }

    [Test]
    public async Task Evaluate_RegisteredCommandAppliesDefaultAndValidationInBindingOrder()
    {
        var invocations = 0;
        var session = new EvaluationSession();
        session.RegisterCommand(
            "Get-Value",
            context =>
            {
                invocations++;
                return CommandResult.FromOutput(context.BoundParameters["$Value"]);
            },
            TypeSymbol.Int,
            parameters:
            [
                new CommandParameter(
                    "Value",
                    TypeSymbol.Int,
                    Position: 0,
                    DefaultValue: new CommandParameterDefault(9),
                    Validations:
                    [new ParameterValidationMetadata(ParameterValidationKind.Range, [1L, 5L])]),
            ]);

        var result = Compilation.CreateScript("Get-Value; Get-Value '03'; Get-Value 8").Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Output).IsEquivalentTo([(object?)9L, 3L]);
        await Assert.That(result.ErrorOutput.Single()).Contains("ValidateRange");
        await Assert.That(invocations).IsEqualTo(2);
    }

    [Test]
    public async Task RegisterCommand_RejectsMalformedValidationMetadata()
    {
        var session = new EvaluationSession();

        var exception = Assert.Throws<ArgumentException>(() => session.RegisterCommand(
            "Test-Value",
            _ => CommandResult.FromOutput(),
            parameters:
            [
                new CommandParameter(
                    "Value",
                    TypeSymbol.String,
                    Validations:
                    [new ParameterValidationMetadata(ParameterValidationKind.Pattern, ["["])]),
            ]));

        await Assert.That(exception.ParamName).IsEqualTo("parameters");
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

    [Test]
    public async Task Modules_ScriptImportIsolatedStateExportsAndQualifiedLookupPersist()
    {
        var root = CreateModuleDirectory();
        try
        {
            var path = Path.Combine(root, "Counter.psm1");
            File.WriteAllText(path, """
                $script:count = 40
                function Get-Counter { $script:count += 1; return $script:count }
                function Get-PrivateValue { return 'private' }
                Export-ModuleMember -Function Get-Counter -Variable '*'
                """);
            var session = new EvaluationSession();

            var module = session.ImportModule(new ModuleImportRequest(path));
            await Assert.That(module.ExportedVariables).IsEquivalentTo(["$count"]);
            await Assert.That(Compilation.CreateScript("$count").Evaluate(session).Value).IsEqualTo(40L);
            var first = Compilation.CreateScript("Get-Counter").Evaluate(session);
            var second = Compilation.CreateScript("Counter\\Get-Counter").Evaluate(session);
            var privateResult = Compilation.CreateScript("Get-PrivateValue").Evaluate(session);

            await Assert.That(module.State).IsEqualTo(ModuleInitializationState.Loaded);
            await Assert.That(module.ExportedFunctions).IsEquivalentTo(["Get-Counter"]);
            await Assert.That(module.ExportedVariables).IsNotEmpty();
            await Assert.That(first.Diagnostics).IsEmpty();
            await Assert.That(first.ErrorOutput).IsEmpty();
            await Assert.That(first.Value).IsEqualTo(41L);
            await Assert.That(second.Value).IsEqualTo(42L);
            await Assert.That(session.GetVariableValue("count")).IsEqualTo(42L);
            await Assert.That(privateResult.Value).IsNull();
            await Assert.That(session.GetModules().Single().Name).IsEqualTo("Counter");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_ManifestSelectsExportsAndRejectsTraversalAndExecutableValues()
    {
        var root = CreateModuleDirectory();
        var outside = CreateModuleDirectory();
        try
        {
            File.WriteAllText(Path.Combine(root, "Safe.psm1"), """
                function Get-Public { return 'public' }
                function Get-Hidden { return 'hidden' }
                """);
            var manifest = Path.Combine(root, "Safe.psd1");
            File.WriteAllText(manifest, """
                @{
                    RootModule = 'Safe.psm1'
                    ModuleVersion = '2.1.0'
                    GUID = '28d33b48-8181-4bf4-b27f-76d76c778b09'
                    FunctionsToExport = @('Get-Public')
                }
                """);
            var session = new EvaluationSession();

            var module = session.ImportModule(new ModuleImportRequest(manifest));

            await Assert.That(module.Version).IsEqualTo(new Version(2, 1, 0));
            await Assert.That(module.ExportedFunctions).IsEquivalentTo(["Get-Public"]);
            await Assert.That(Compilation.CreateScript("Get-Public").Evaluate(session).Value)
                .IsEqualTo("public");
            await Assert.That(Compilation.CreateScript("Get-Hidden").Evaluate(session).Value).IsNull();

            File.WriteAllText(manifest, "@{ RootModule = '../escape.psm1'; ModuleVersion = '1.0' }");
            Assert.Throws<Exception>(() =>
                new EvaluationSession().ImportModule(new ModuleImportRequest(manifest)));
            File.WriteAllText(manifest, "@{ RootModule = $(Get-Content secret.txt) }");
            Assert.Throws<Exception>(() =>
                new EvaluationSession().ImportModule(new ModuleImportRequest(manifest)));
            File.WriteAllText(manifest, "@{ RootModule = 'Safe.psm1' }; Get-Content secret.txt");
            Assert.Throws<Exception>(() =>
                new EvaluationSession().ImportModule(new ModuleImportRequest(manifest)));

            var outsideScript = Path.Combine(outside, "Outside.psm1");
            File.WriteAllText(outsideScript, "function Get-Outside { return 'outside' }");
            var linkedScript = Path.Combine(root, "Linked.psm1");
            try
            {
                File.CreateSymbolicLink(linkedScript, outsideScript);
                File.WriteAllText(manifest, "@{ RootModule = 'Linked.psm1'; ModuleVersion = '1.0' }");
                Assert.Throws<Exception>(() =>
                    new EvaluationSession().ImportModule(new ModuleImportRequest(manifest)));
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                // The traversal checks above remain authoritative on hosts that disallow symlink creation.
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Test]
    public async Task Modules_RemoveAndForceReloadInvalidatePublishedResolution()
    {
        var root = CreateModuleDirectory();
        try
        {
            var path = Path.Combine(root, "Reload.psm1");
            File.WriteAllText(path, "function Get-Version { return 1 }");
            var session = new EvaluationSession();
            _ = session.ImportModule(new ModuleImportRequest(path));
            await Assert.That(Compilation.CreateScript("Get-Version").Evaluate(session).Value).IsEqualTo(1L);

            File.WriteAllText(path, "function Get-Version { return 2 }");
            _ = session.ImportModule(new ModuleImportRequest(path, Force: true));
            await Assert.That(Compilation.CreateScript("Get-Version").Evaluate(session).Value).IsEqualTo(2L);
            await Assert.That(session.RemoveModule("Reload")).IsTrue();
            await Assert.That(Compilation.CreateScript("Get-Version").Evaluate(session).Value).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_DiscoverySelectsVersionAndAutoloadHonorsPreferenceAndQualifiedName()
    {
        var root = CreateModuleDirectory();
        try
        {
            WriteVersionedModule(root, "Auto", "1.0.0", "one");
            WriteVersionedModule(root, "Auto", "2.0.0", "two");
            var session = new EvaluationSession { ModulePaths = [root] };

            var autoloaded = Compilation.CreateScript("Get-Auto").Evaluate(session);

            await Assert.That(autoloaded.Value).IsEqualTo("two");
            await Assert.That(session.GetModules().Single().Version).IsEqualTo(new Version(2, 0, 0));
            await Assert.That(session.RemoveModule("Auto")).IsTrue();
            var required = session.ImportModule(new ModuleImportRequest(
                "Auto", RequiredVersion: new Version(1, 0, 0)));
            await Assert.That(required.Version).IsEqualTo(new Version(1, 0, 0));
            await Assert.That(Compilation.CreateScript("Auto\\Get-Auto").Evaluate(session).Value)
                .IsEqualTo("one");

            await Assert.That(session.RemoveModule("Auto")).IsTrue();
            _ = Compilation.CreateScript("$PSModuleAutoLoadingPreference = 'None'").Evaluate(session);
            await Assert.That(Compilation.CreateScript("Get-Auto").Evaluate(session).Value).IsNull();
            _ = Compilation.CreateScript("$PSModuleAutoLoadingPreference = 'ModuleQualified'").Evaluate(session);
            await Assert.That(Compilation.CreateScript("Auto\\Get-Auto").Evaluate(session).Value)
                .IsEqualTo("two");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_RequiredNestedAliasPrefixAndNoClobberResolveDeterministically()
    {
        var root = CreateModuleDirectory();
        try
        {
            var dependency = Path.Combine(root, "Dependency");
            Directory.CreateDirectory(dependency);
            File.WriteAllText(Path.Combine(dependency, "Dependency.psm1"),
                "function Get-Dependency { return 'dependency' }");
            File.WriteAllText(Path.Combine(dependency, "Dependency.psd1"), """
                @{ RootModule = 'Dependency.psm1'; ModuleVersion = '1.0.0' }
                """);
            var module = Path.Combine(root, "Composite");
            Directory.CreateDirectory(module);
            File.WriteAllText(Path.Combine(module, "Nested.psm1"), """
                function Get-Nested { return 'nested' }
                """);
            File.WriteAllText(Path.Combine(module, "Composite.psm1"), """
                function Get-Composite { return 'module' }
                function Get-AliasTarget { return 'alias' }
                Set-Alias ga Get-AliasTarget
                Export-ModuleMember -Function @('Get-Composite', 'Get-Nested') -Alias ga
                """);
            File.WriteAllText(Path.Combine(module, "Composite.psd1"), """
                @{
                    RootModule = 'Composite.psm1'
                    ModuleVersion = '1.0.0'
                    RequiredModules = @(@{ ModuleName = 'Dependency'; RequiredVersion = '1.0.0' })
                    NestedModules = @('Nested.psm1')
                    FunctionsToExport = @('Get-Composite', 'Get-Nested')
                    AliasesToExport = @('ga')
                }
                """);
            var session = new EvaluationSession { ModulePaths = [root] };
            session.RegisterCommand("Get-Composite", _ => CommandResult.FromOutput("session"));

            var imported = session.ImportModule(new ModuleImportRequest(
                "Composite", Prefix: "Pwr", NoClobber: true));

            await Assert.That(imported.RequiredModules).IsEquivalentTo(["Dependency"]);
            await Assert.That(imported.NestedModules).IsEquivalentTo(["Nested.psm1"]);
            await Assert.That(Compilation.CreateScript("Get-Composite").Evaluate(session).Value)
                .IsEqualTo("session");
            await Assert.That(Compilation.CreateScript("Get-PwrComposite").Evaluate(session).Value)
                .IsEqualTo("module");
            await Assert.That(Compilation.CreateScript("Get-PwrNested").Evaluate(session).Value)
                .IsEqualTo("nested");
            await Assert.That(Compilation.CreateScript("Composite\\ga").Evaluate(session).Value)
                .IsEqualTo("alias");
            await Assert.That(session.GetModules().Select(item => item.Name).ToArray())
                .IsEquivalentTo(["Dependency", "Composite"]);
            _ = Compilation.CreateScript("$PSModuleAutoLoadingPreference = 'None'").Evaluate(session);
            await Assert.That(Compilation.CreateScript("Get-Dependency").Evaluate(session).Value).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_CyclicDependenciesFailWithoutPartialLoadAndCanRetry()
    {
        var root = CreateModuleDirectory();
        try
        {
            WriteManifestModule(root, "CycleA", "CycleB");
            WriteManifestModule(root, "CycleB", "CycleA");
            var session = new EvaluationSession { ModulePaths = [root] };

            Assert.Throws<Exception>(() => session.ImportModule(new ModuleImportRequest("CycleA")));
            await Assert.That(session.GetModules()).IsEmpty();

            File.WriteAllText(Path.Combine(root, "CycleB", "CycleB.psd1"), """
                @{ RootModule = 'CycleB.psm1'; ModuleVersion = '1.0.0' }
                """);
            var retried = session.ImportModule(new ModuleImportRequest("CycleA"));
            await Assert.That(retried.State).IsEqualTo(ModuleInitializationState.Loaded);
            await Assert.That(session.GetModules().Count).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_ConcurrentImportInitializesCanonicalModuleOnce()
    {
        var root = CreateModuleDirectory();
        try
        {
            var path = Path.Combine(root, "Once.psm1");
            File.WriteAllText(path, "function Get-Once { return 'once' }");
            var session = new EvaluationSession();

            var imports = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
                session.ImportModule(new ModuleImportRequest(path)))).ToArray();
            await Task.WhenAll(imports);

            await Assert.That(session.GetModules().Count).IsEqualTo(1);
            await Assert.That(imports.Select(task => task.Result.RootPath).Distinct().Count()).IsEqualTo(1);
            await Assert.That(Compilation.CreateScript("Get-Once").Evaluate(session).Value).IsEqualTo("once");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_BootstrapCommandsAndInterpreterFallbackPersistAcrossSubmissions()
    {
        var root = CreateModuleDirectory();
        try
        {
            var path = Path.Combine(root, "Fallback.psm1");
            File.WriteAllText(path, """
                trap { }
                function Get-Fallback { return 'fallback' }
                Export-ModuleMember -Function Get-Fallback
                """);
            var session = new EvaluationSession();
            var escapedPath = path.Replace("'", "''", StringComparison.Ordinal);

            var imported = Compilation.CreateScript(
                $"Import-Module '{escapedPath}' -PassThru").Evaluate(session);
            var invoked = Compilation.CreateScript("Get-Fallback").Evaluate(session);
            var listed = Compilation.CreateScript("Get-Module Fallback").Evaluate(session);
            var removed = Compilation.CreateScript("Remove-Module Fallback").Evaluate(session);

            await Assert.That(imported.Value).IsTypeOf<ModuleInfo>();
            await Assert.That(invoked.Value).IsEqualTo("fallback");
            await Assert.That(listed.Value).IsTypeOf<ModuleInfo>();
            await Assert.That(removed.Diagnostics).IsEmpty();
            await Assert.That(Compilation.CreateScript("Get-Fallback").Evaluate(session).Value).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_RemovalDuringActiveFrameCompletesThenInvalidatesResolution()
    {
        var root = CreateModuleDirectory();
        try
        {
            var path = Path.Combine(root, "SelfRemoving.psm1");
            File.WriteAllText(path, """
                function Invoke-SelfRemoval {
                    Remove-Module SelfRemoving
                    return 'completed'
                }
                Export-ModuleMember -Function Invoke-SelfRemoval
                """);
            var session = new EvaluationSession();
            _ = session.ImportModule(new ModuleImportRequest(path));

            var result = Compilation.CreateScript("Invoke-SelfRemoval").Evaluate(session);

            await Assert.That(result.Value).IsEqualTo("completed");
            await Assert.That(session.GetModules()).IsEmpty();
            await Assert.That(Compilation.CreateScript("Invoke-SelfRemoval").Evaluate(session).Value).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_FunctionLocalAndGlobalImportScopesControlCallerVisibility()
    {
        var root = CreateModuleDirectory();
        try
        {
            var directory = Path.Combine(root, "Scoped");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "Scoped.psm1"),
                "function Get-Scoped { return 'visible' }");
            var session = new EvaluationSession { ModulePaths = [root] };
            _ = Compilation.CreateScript("""
                function Import-Locally { Import-Module Scoped -Scope Local }
                Import-Locally
                $PSModuleAutoLoadingPreference = 'None'
                """).Evaluate(session);

            var hidden = Compilation.CreateScript("Get-Scoped").Evaluate(session);

            await Assert.That(session.GetModules().Single().Name).IsEqualTo("Scoped");
            await Assert.That(hidden.Value).IsNull();
            await Assert.That(session.RemoveModule("Scoped")).IsTrue();

            _ = Compilation.CreateScript("""
                function Import-Globally { Import-Module Scoped -Scope Global }
                Import-Globally
                """).Evaluate(session);
            await Assert.That(Compilation.CreateScript("Get-Scoped").Evaluate(session).Value)
                .IsEqualTo("visible");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_ScriptLocalImportExpiresWhenFileEvaluationReturns()
    {
        var root = CreateModuleDirectory();
        try
        {
            var directory = Path.Combine(root, "ScriptScoped");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "ScriptScoped.psm1"),
                "function Get-ScriptScoped { return 'script' }");
            var session = new EvaluationSession { ModulePaths = [root] };

            var script = Compilation.CreateScript(
                "Import-Module ScriptScoped -Scope Local",
                filePath: Path.Combine(root, "caller.ps1"));
            _ = script.Evaluate(session);
            _ = Compilation.CreateScript("$PSModuleAutoLoadingPreference = 'None'").Evaluate(session);

            await Assert.That(session.GetModules().Single().Name).IsEqualTo("ScriptScoped");
            await Assert.That(Compilation.CreateScript("Get-ScriptScoped").Evaluate(session).Value).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_LastImportShadowsWhileQualifiedLookupAndNoClobberRemainStable()
    {
        var root = CreateModuleDirectory();
        try
        {
            var firstPath = Path.Combine(root, "First.psm1");
            var secondPath = Path.Combine(root, "Second.psm1");
            File.WriteAllText(firstPath, "function Get-Same { return 'first' }");
            File.WriteAllText(secondPath, "function Get-Same { return 'second' }");
            var session = new EvaluationSession();
            _ = session.ImportModule(new ModuleImportRequest(firstPath));
            _ = session.ImportModule(new ModuleImportRequest(secondPath));

            await Assert.That(Compilation.CreateScript("Get-Same").Evaluate(session).Value)
                .IsEqualTo("second");
            await Assert.That(Compilation.CreateScript("First\\Get-Same").Evaluate(session).Value)
                .IsEqualTo("first");
            await Assert.That(session.RemoveModule("First")).IsTrue();
            await Assert.That(session.RemoveModule("Second")).IsTrue();
            session.RegisterCommand("Get-Same", _ => CommandResult.FromOutput("registered"));
            _ = session.ImportModule(new ModuleImportRequest(secondPath, NoClobber: true));
            await Assert.That(Compilation.CreateScript("Get-Same").Evaluate(session).Value)
                .IsEqualTo("registered");
            await Assert.That(Compilation.CreateScript("Second\\Get-Same").Evaluate(session).Value)
                .IsEqualTo("second");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Modules_WildcardExportsAndPlatformCaseRulesMatchTheHostFilesystem()
    {
        var root = CreateModuleDirectory();
        try
        {
            var directory = Path.Combine(root, "CaseModule");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "CaseModule.psm1"), """
                function Get-One { return 1 }
                function Set-One { return 2 }
                """);
            File.WriteAllText(Path.Combine(directory, "CaseModule.psd1"), """
                @{
                    RootModule = 'CaseModule.psm1'
                    ModuleVersion = '1.0.0'
                    FunctionsToExport = @('Get-*')
                }
                """);
            var session = new EvaluationSession { ModulePaths = [root] };

            if (OperatingSystem.IsWindows())
                _ = session.ImportModule(new ModuleImportRequest("casemodule"));
            else
                Assert.Throws<Exception>(() => session.ImportModule(new ModuleImportRequest("casemodule")));
            if (!OperatingSystem.IsWindows()) _ = session.ImportModule(new ModuleImportRequest("CaseModule"));

            await Assert.That(session.GetModules().Single().ExportedFunctions)
                .IsEquivalentTo(["Get-One"]);
            await Assert.That(Compilation.CreateScript("Get-One").Evaluate(session).Value).IsEqualTo(1L);
            await Assert.That(Compilation.CreateScript("Set-One").Evaluate(session).Value).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Evaluate_ExplicitGlobalAndScriptScopeWritesBypassFunctionLocals()
    {
        var session = new EvaluationSession();
        var result = Compilation.CreateScript("""
            $global:value = 1
            function Update-Scopes {
                $global:value += 1
                $script:scriptValue = 7
            }
            Update-Scopes
            @($value, $scriptValue)
            """).Evaluate(session);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(session.GetVariableValue("value")).IsEqualTo(2L);
        await Assert.That(session.GetVariableValue("scriptValue")).IsEqualTo(7L);
        var persisted = Compilation.CreateScript("@($value, $scriptValue)").Evaluate(session);
        await Assert.That((object?[])persisted.Value!).IsEquivalentTo([(object?)2L, 7L]);
    }

    private static void WriteVersionedModule(
        string root,
        string name,
        string version,
        string output)
    {
        var directory = Path.Combine(root, name, version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".psm1"),
            $"function Get-{name} {{ return '{output}' }}");
        File.WriteAllText(Path.Combine(directory, name + ".psd1"), $$"""
            @{
                RootModule = '{{name}}.psm1'
                ModuleVersion = '{{version}}'
                FunctionsToExport = @('Get-{{name}}')
            }
            """);
    }

    private static void WriteManifestModule(string root, string name, string required)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".psm1"),
            $"function Get-{name} {{ return '{name}' }}");
        File.WriteAllText(Path.Combine(directory, name + ".psd1"), $$"""
            @{
                RootModule = '{{name}}.psm1'
                ModuleVersion = '1.0.0'
                RequiredModules = @('{{required}}')
            }
            """);
    }

    private static string CreateModuleDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "pwr-module-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}

internal enum FunctionTestMode
{
    Slow,
    Fast,
}
