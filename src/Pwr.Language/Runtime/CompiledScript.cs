using Pwr.Language.Diagnostics;

namespace Pwr.Language.Runtime;

/// <summary>A reusable bytecode program that can execute against persistent session state.</summary>
public sealed class CompiledScript
{
    private readonly BytecodeProgram _program;
    private readonly Func<long[], long>? _numericEntryPoint;
    private readonly NumericInterpreterProgram? _numericInterpreterProgram;

    internal CompiledScript(BytecodeProgram program)
    {
        _program = program;
        NumericJitCompiler.TryCompile(program, out _numericEntryPoint);
        NumericBytecodeInterpreter.TryCompile(program, out _numericInterpreterProgram);
    }

    /// <summary>Executes the already-lowered program without parsing, analysis, or binding.</summary>
    public EvaluationResult Evaluate(
        EvaluationSession? session = null,
        BytecodeExecutionMode executionMode = BytecodeExecutionMode.Automatic)
    {
        if (executionMode is not (BytecodeExecutionMode.Automatic or BytecodeExecutionMode.VirtualMachine))
        {
            throw new ArgumentOutOfRangeException(nameof(executionMode));
        }
        session ??= new EvaluationSession();
        var errorStart = session.ErrorCount;
        var streamStart = session.GetStreamIndices();
        if (executionMode == BytecodeExecutionMode.Automatic &&
            _numericEntryPoint is not null &&
            !session.CancellationToken.CanBeCanceled)
        {
            var globals = new long[_program.Globals.Count];
            for (var index = 0; index < globals.Length; index++)
            {
                globals[index] = Convert.ToInt64(
                    session.GetVariable(_program.Globals[index].Name) ?? 0L,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            var value = _numericEntryPoint(globals);
            for (var index = 0; index < globals.Length; index++)
            {
                var metadata = _program.Globals[index];
                session.SetVariable(
                    metadata.Name, globals[index], metadata.Type, metadata.IsExplicitlyTyped);
            }
            var streams = session.GetStreamsSince(streamStart);
            return new EvaluationResult(
                value,
                [],
                ExecutionEngine.TieredJit,
                session.GetErrorsSince(errorStart),
                [value],
                session.GetErrorRecordsSince(errorStart),
                streams.Warnings,
                streams.Verbose,
                streams.Debug,
                streams.Information,
                streams.Progress);
        }
        var virtualMachine = new VirtualMachine(_program, session, _numericInterpreterProgram);
        var interpretedValue = virtualMachine.Execute();
        var interpretedStreams = session.GetStreamsSince(streamStart);
        return new EvaluationResult(
            interpretedValue,
            [],
            ExecutionEngine.Bytecode,
            session.GetErrorsSince(errorStart),
            virtualMachine.SuccessOutput,
            session.GetErrorRecordsSince(errorStart),
            interpretedStreams.Warnings,
            interpretedStreams.Verbose,
            interpretedStreams.Debug,
            interpretedStreams.Information,
            interpretedStreams.Progress);
    }
}

/// <summary>The result of attempting to lower a compilation completely to bytecode.</summary>
public sealed record BytecodeCompilationResult(
    CompiledScript? Script,
    IReadOnlyList<Diagnostic> Diagnostics,
    string? UnsupportedFeature)
{
    public bool Succeeded => Script is not null && Diagnostics.Count == 0;
}
