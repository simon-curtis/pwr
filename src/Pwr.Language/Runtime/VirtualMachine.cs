using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Executes lowered instructions against persistent session state.</summary>
internal sealed class VirtualMachine
{
    private const string PartialPipelineOutputKey = "Pwr.PartialPipelineOutput";
    private readonly BytecodeProgram _program;
    private readonly EvaluationSession _session;
    private readonly VmValue[] _globals;
    private readonly SharedGlobalState _globalState;
    private readonly List<object?> _successOutput = [];
    private readonly NumericInterpreterProgram? _numericProgram;
    private readonly int _maximumLocalCount;
    private readonly int _maximumInstructionCount;

    public IReadOnlyList<object?> SuccessOutput => _successOutput;

    public VirtualMachine(
        BytecodeProgram program,
        EvaluationSession session,
        NumericInterpreterProgram? numericProgram = null)
        : this(program, session, numericProgram, null)
    {
    }

    private VirtualMachine(
        BytecodeProgram program,
        EvaluationSession session,
        NumericInterpreterProgram? numericProgram,
        SharedGlobalState? globalState)
    {
        _program = program;
        _session = session;
        if (numericProgram is null)
        {
            _ = NumericBytecodeInterpreter.TryCompile(program, out numericProgram);
        }
        _numericProgram = numericProgram;
        _maximumLocalCount = program.Functions.Count == 0
            ? program.EntryPoint.LocalCount
            : Math.Max(program.EntryPoint.LocalCount, program.Functions.Values.Max(item => item.LocalCount));
        _maximumInstructionCount = program.Functions.Count == 0
            ? program.EntryPoint.Instructions.Length
            : Math.Max(
                program.EntryPoint.Instructions.Length,
                program.Functions.Values.Max(item => item.Instructions.Length));
        if (_numericProgram is not null)
        {
            _globalState = null!;
            _globals = [];
            return;
        }
        _globalState = globalState ?? new SharedGlobalState(session);
        _globals = _globalState.GetGlobals(program);
        _globalState.Reload(program, _globals);
    }

    public object? Execute()
    {
        _session.RegisterFunctions(_program);
        if (_numericProgram is not null)
        {
            return NumericBytecodeInterpreter.Execute(
                _program, _numericProgram, _session, _successOutput);
        }
        VmValue result;
        try
        {
            result = ExecuteFunction(_program, _program.EntryPoint, [], [], isEntryPoint: true);
        }
        catch (ScriptThrowException exception)
        {
            _session.RecordError(exception, writeOutput: true);
            result = VmValue.Null;
        }
        finally
        {
            _globalState.Flush(_program, _globals);
            _globalState.Commit();
        }
        return result.ToObject();
    }

    private VmValue ExecuteFunction(
        BytecodeProgram program,
        BytecodeFunction function,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        bool isEntryPoint = false)
    {
        using var publicationScope = isEntryPoint || !ImportsModule(function)
            ? null
            : _session.EnterFunctionPublicationScope(function.Name);
        var startingProgram = program;
        var startingGlobals = _globalState.GetGlobals(program);
        var currentProgram = program;
        var globals = startingGlobals;
        var locals = new VmValue[Math.Max(_maximumLocalCount, function.LocalCount)];
        if (!BindArguments(function, locals, arguments, parameterNames)) return VmValue.Null;
        var instructions = function.Instructions;
        var stack = new VmStack(Math.Max(_maximumInstructionCount, 8));
        var result = VmValue.Null;
        var instructionPointer = 0;
        var cancellationToken = _session.CancellationToken;
        var caughtExceptions = new Stack<CaughtExceptionContext>();
        var predicates = new Stack<PredicateExecutionContext>();
        PendingTransfer? pendingTransfer = null;
        var shouldReturn = false;
        var returnValue = VmValue.Null;
        Exception? escapedException = null;

        VmValue Complete(VmValue value)
        {
            if (!ReferenceEquals(currentProgram, startingProgram))
            {
                _globalState.Flush(currentProgram, globals);
                _globalState.Reload(startingProgram, startingGlobals);
            }
            return value;
        }

        void DispatchTransfer(PendingTransfer transfer)
        {
            if (transfer.NextFinally < transfer.FinallyTargets.Length)
            {
                pendingTransfer = transfer with { NextFinally = transfer.NextFinally + 1 };
                instructionPointer = transfer.FinallyTargets[transfer.NextFinally];
                return;
            }

            pendingTransfer = transfer.Parent;
            CleanupPredicates(transfer.Kind == TransferKind.Jump ? transfer.Target : -1);
            switch (transfer.Kind)
            {
                case TransferKind.Jump:
                    if (transfer.CatchClause is not null && transfer.Exception is ScriptThrowException caught)
                    {
                        locals[transfer.CatchClause.ErrorSlot] = VmValue.FromObject(caught.ErrorRecord);
                        caughtExceptions.Push(new CaughtExceptionContext(transfer.CatchClause, caught));
                    }
                    else if (transfer.Exception is ScriptThrowException statementError)
                    {
                        _session.RecordError(statementError, writeOutput: true);
                        RefreshErrorVariable();
                        stack.Clear();
                    }
                    instructionPointer = transfer.Target;
                    break;
                case TransferKind.Return:
                    shouldReturn = true;
                    returnValue = transfer.Value;
                    break;
                case TransferKind.Exception:
                    escapedException = transfer.Exception;
                    break;
            }
        }

        void BeginTransfer(PendingTransfer transfer, int source)
        {
            var parent = pendingTransfer is not null && transfer.Kind == TransferKind.Jump && transfer.Target >= 0 &&
                function.ExceptionRegions.Any(region =>
                    region.IsInFinally(source) && region.IsInFinally(transfer.Target))
                ? pendingTransfer
                : null;
            while (caughtExceptions.TryPeek(out var caught) &&
                (transfer.Target < 0 || transfer.Target < caught.Clause.Start || transfer.Target >= caught.Clause.End))
            {
                _ = caughtExceptions.Pop();
            }

            var finalizers = function.ExceptionRegions
                .Where(region => region.Contains(source) && !region.IsInFinally(source) &&
                    region.FinallyStart is not null &&
                    (transfer.Target < 0 || !region.Contains(transfer.Target)))
                .OrderBy(region => (region.FinallyEnd ?? 0) - (region.FinallyStart ?? 0) +
                    region.TryEnd - region.TryStart)
                .Select(region => region.FinallyStart!.Value)
                .ToArray();
            DispatchTransfer(transfer with { FinallyTargets = finalizers, NextFinally = 0, Parent = parent });
        }

        void BeginExceptionTransfer(Exception exception, int source)
        {
            BytecodeCatchClause? catchClause = null;
            var scriptException = exception switch
            {
                ScriptThrowException existing => existing,
                _ when !RuntimeErrorFactory.IsCatchable(exception) => null,
                _ => ScriptThrowException.FromRuntime(exception),
            };
            if (scriptException is not null)
            {
                _session.RecordError(scriptException, writeOutput: false);
                RefreshErrorVariable();
                catchClause = function.ExceptionRegions
                    .Where(region => region.IsInTry(source))
                    .OrderBy(region => region.TryEnd - region.TryStart)
                    .SelectMany(region => region.Catches)
                    .FirstOrDefault(clause => clause.Types.Count == 0 || clause.Types.Any(type =>
                        type.IsAssignableFrom(scriptException.CatchType)));
                exception = scriptException;
            }
            var statementTarget = catchClause is null &&
                scriptException?.TerminationKind == ErrorTerminationKind.Statement
                ? FindStatementTarget(source)
                : -1;
            BeginTransfer(new PendingTransfer(
                catchClause is null && statementTarget < 0 ? TransferKind.Exception : TransferKind.Jump,
                catchClause?.Start ?? statementTarget,
                VmValue.Null,
                exception,
                catchClause,
                [],
                0,
                null), source);
        }

        int FindStatementTarget(int source)
        {
            var protectedEnd = function.ExceptionRegions
                .Where(region => region.Contains(source))
                .Select(region => region.End)
                .DefaultIfEmpty(source + 1)
                .Max();
            return function.StatementRegions
                .Where(region => source >= region.Start && source < region.End && region.End >= protectedEnd)
                .OrderBy(region => region.End - region.Start)
                .Select(region => region.End)
                .DefaultIfEmpty(-1)
                .First();
        }

        void RefreshErrorVariable()
        {
            for (var index = 0; index < currentProgram.Globals.Count; index++)
            {
                if (currentProgram.Globals[index].Name.Equals("$Error", StringComparison.OrdinalIgnoreCase))
                {
                    globals[index] = VmValue.FromObject(_session.GetErrorHistory());
                }
            }
        }

        void CleanupPredicates(int target)
        {
            while (predicates.TryPeek(out var predicate) && !predicate.Contains(target))
            {
                RestorePredicate(predicates.Pop());
            }
        }

        static void RestorePredicate(PredicateExecutionContext predicate)
        {
            for (var index = 0; index < predicate.Slots.Length; index++)
            {
                var slot = predicate.Slots[index];
                if (slot.IsLocal) predicate.Locals[slot.Slot] = predicate.SavedValues[index];
                else predicate.Globals[slot.Slot] = predicate.SavedValues[index];
            }
        }

        while ((uint)instructionPointer < (uint)instructions.Length)
        {
            var instructionIndex = instructionPointer;
            var instruction = instructions[instructionPointer++];
            try
            {
                switch (instruction.Code)
                {
                    case OpCode.PushConstant:
                        stack.Push(VmValue.FromObject(instruction.Data));
                        break;
                    case OpCode.LoadGlobal:
                        stack.Push(globals[instruction.Operand]);
                        break;
                    case OpCode.StoreGlobal:
                        globals[instruction.Operand] = stack.Pop();
                        break;
                    case OpCode.LoadLocal:
                        stack.Push(locals[instruction.Operand]);
                        break;
                    case OpCode.StoreLocal:
                        locals[instruction.Operand] = stack.Pop();
                        break;
                    case OpCode.Duplicate:
                        stack.Push(stack.Peek());
                        break;
                    case OpCode.Pop:
                        _ = stack.Pop();
                        break;
                    case OpCode.SetResult:
                        result = Materialize(stack.Pop(), currentProgram, globals);
                        if (predicates.TryPeek(out var activePredicate))
                        {
                            AppendOutput(activePredicate.Output, result.ToObject());
                        }
                        else if (isEntryPoint)
                        {
                            AppendSuccessOutput(result.ToObject());
                        }
                        break;
                    case OpCode.Unary:
                        stack.Push(ApplyUnary(stack.Pop(), (BytecodeUnaryOperator)instruction.Operand));
                        break;
                    case OpCode.Binary:
                        var right = stack.Pop();
                        var left = stack.Pop();
                        stack.Push(ApplyBinary(left, (BytecodeBinaryOperator)instruction.Operand, right));
                        break;
                    case OpCode.Convert:
                        stack.Push(VmValue.FromObject(ConvertValue(stack.Pop().ToObject(), (Type)instruction.Data!)));
                        break;
                    case OpCode.ConvertParameter:
                        var conversionSite = (ParameterConversionSite)instruction.Data!;
                        var unconverted = stack.Pop().ToObject();
                        if (!PowerShellValueConverter.TryConvert(unconverted, conversionSite.Type, out var converted))
                        {
                            throw RuntimeErrorFactory.Binding(PowerShellValueConverter.CreateBindingError(
                                "function", function.Name, conversionSite.Name, unconverted, conversionSite.Type));
                        }
                        stack.Push(VmValue.FromObject(converted));
                        break;
                    case OpCode.BuildArray:
                        stack.Push(VmValue.FromObject(PopArguments(ref stack, instruction.Operand)));
                        break;
                    case OpCode.BuildHashtable:
                        stack.Push(VmValue.FromObject(BuildHashtable(ref stack, (string[])instruction.Data!)));
                        break;
                    case OpCode.GetIndex:
                        var index = stack.Pop().ToObject();
                        stack.Push(VmValue.FromObject(GetIndex(stack.Pop().ToObject(), index)));
                        break;
                    case OpCode.GetMember:
                        stack.Push(VmValue.FromObject(GetMember(
                            stack.Pop().ToObject(), (string)instruction.Data!, isStatic: false)));
                        break;
                    case OpCode.GetStaticMember:
                        stack.Push(VmValue.FromObject(GetMember(
                            stack.Pop().ToObject(), (string)instruction.Data!, isStatic: true)));
                        break;
                    case OpCode.InvokeMember:
                        var memberSite = (MemberCallSite)instruction.Data!;
                        var memberArguments = PopArguments(ref stack, memberSite.ArgumentCount);
                        var receiver = stack.Pop().ToObject();
                        stack.Push(VmValue.FromObject(InvokeBestMethod(receiver, memberSite, memberArguments)));
                        break;
                    case OpCode.InvokeDelegate:
                        var delegateArguments = PopArguments(ref stack, instruction.Operand);
                        stack.Push(VmValue.FromObject(
                            stack.Pop().ToObject() is Delegate callable ? callable.DynamicInvoke(delegateArguments) : null));
                        break;
                    case OpCode.GetEnumerator:
                        stack.Push(VmValue.FromObject((stack.Pop().ToObject() as IEnumerable)?.GetEnumerator()));
                        break;
                    case OpCode.GetSwitchEnumerator:
                        stack.Push(VmValue.FromObject(SwitchMatcher.GetInputEnumerator(stack.Pop().ToObject())));
                        break;
                    case OpCode.EnumeratorMoveNext:
                        stack.Push(VmValue.FromBoolean(
                            stack.Pop().ToObject() is IEnumerator enumerator && enumerator.MoveNext()));
                        break;
                    case OpCode.EnumeratorCurrent:
                        stack.Push(VmValue.FromObject((stack.Pop().ToObject() as IEnumerator)?.Current));
                        break;
                    case OpCode.DisposeEnumerator:
                        (stack.Pop().ToObject() as IDisposable)?.Dispose();
                        break;
                    case OpCode.SwitchMatch:
                        var switchLabel = stack.Pop().ToObject();
                        var switchValue = stack.Pop().ToObject();
                        stack.Push(VmValue.FromBoolean(SwitchMatcher.IsMatch(
                            switchValue, switchLabel, (SwitchMatchOptions)instruction.Data!)));
                        break;
                    case OpCode.BeginPredicate:
                        var predicateSlots = (PredicateVariableSlot[])instruction.Data!;
                        var savedValues = new VmValue[predicateSlots.Length];
                        for (var predicateIndex = 0; predicateIndex < predicateSlots.Length; predicateIndex++)
                        {
                            var slot = predicateSlots[predicateIndex];
                            savedValues[predicateIndex] = slot.IsLocal ? locals[slot.Slot] : globals[slot.Slot];
                        }
                        predicates.Push(new PredicateExecutionContext(
                            instructionPointer,
                            instruction.Operand,
                            predicateSlots,
                            savedValues,
                            locals,
                            globals,
                            []));
                        break;
                    case OpCode.EndPredicate:
                        if (!predicates.TryPop(out var completedPredicate))
                        {
                            throw new InvalidOperationException(
                                "A predicate completed without an active predicate region.");
                        }
                        RestorePredicate(completedPredicate);
                        stack.Push(VmValue.FromObject(CollapseOutput(completedPredicate.Output)));
                        break;
                    case OpCode.CapturePredicateReturn:
                        if (!predicates.TryPeek(out var returningPredicate))
                        {
                            throw new InvalidOperationException(
                                "A predicate return occurred without an active predicate region.");
                        }
                        AppendOutput(returningPredicate.Output,
                            Materialize(stack.Pop(), currentProgram, globals).ToObject());
                        break;
                    case OpCode.CheckCancellation:
                        cancellationToken.ThrowIfCancellationRequested();
                        break;
                    case OpCode.Jump:
                        if (instruction.Operand < instructionPointer && cancellationToken.CanBeCanceled)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                        instructionPointer = instruction.Operand;
                        break;
                    case OpCode.Leave:
                        BeginTransfer(new PendingTransfer(
                            TransferKind.Jump, instruction.Operand, VmValue.Null, null, null, [], 0, null), instructionIndex);
                        break;
                    case OpCode.JumpIfFalse:
                        if (!stack.Pop().IsTrue()) instructionPointer = instruction.Operand;
                        break;
                    case OpCode.Throw:
                        throw instruction.Operand == 0 && caughtExceptions.TryPeek(out var caught)
                            ? caught.Exception
                            : new ScriptThrowException(instruction.Operand == 0 ? null : stack.Pop().ToObject());
                    case OpCode.EndFinally:
                        if (pendingTransfer is null)
                        {
                            throw new InvalidOperationException("A finally block completed without an active transfer.");
                        }
                        DispatchTransfer(pendingTransfer);
                        break;
                    case OpCode.Call:
                        var callSite = (CallSite)instruction.Data!;
                        var callArguments = PopArguments(ref stack, callSite.ArgumentCount);
                        stack.Push(InvokeCall(
                            currentProgram,
                            globals,
                            callSite,
                            callArguments,
                            [],
                            hasPipelineInput: false,
                            preserveStream: false));
                        break;
                    case OpCode.TailCall:
                        var tailCallSite = (CallSite)instruction.Data!;
                        if (!currentProgram.Functions.TryGetValue(tailCallSite.Name, out var tailFunction))
                        {
                            throw new InvalidOperationException(
                                $"Tail-call target '{tailCallSite.Name}' is not part of the current bytecode program.");
                        }
                        if (locals.Length < tailFunction.LocalCount) Array.Resize(ref locals, tailFunction.LocalCount);
                        stack.EnsureCapacity(Math.Max(tailFunction.Instructions.Length, 8));
                        if (!stack.RebindTailArguments(
                            tailFunction,
                            locals,
                            tailCallSite.ParameterNames,
                            tailCallSite.ArgumentCount,
                            out var bindingError))
                        {
                            throw RuntimeErrorFactory.Binding(bindingError!);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        function = tailFunction;
                        instructions = function.Instructions;
                        instructionPointer = 0;
                        break;
                    case OpCode.TailCallSession:
                        var sessionTailSite = (CallSite)instruction.Data!;
                        if (!_session.TryGetFunction(sessionTailSite.Name, out var sessionTailFunction))
                        {
                            throw ScriptThrowException.FromRuntime(new InvalidOperationException(
                                $"Function '{sessionTailSite.Name}' is no longer available."));
                        }
                        if (locals.Length < sessionTailFunction.Function.LocalCount)
                        {
                            Array.Resize(ref locals, sessionTailFunction.Function.LocalCount);
                        }
                        stack.EnsureCapacity(Math.Max(sessionTailFunction.Function.Instructions.Length, 8));
                        if (!stack.RebindTailArguments(
                            sessionTailFunction.Function,
                            locals,
                            sessionTailSite.ParameterNames,
                            sessionTailSite.ArgumentCount,
                            out var sessionBindingError))
                        {
                            throw RuntimeErrorFactory.Binding(sessionBindingError!);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(currentProgram, sessionTailFunction.Program))
                        {
                            _globalState.Flush(currentProgram, globals);
                            currentProgram = sessionTailFunction.Program;
                            globals = _globalState.GetGlobals(currentProgram);
                            _globalState.Reload(currentProgram, globals);
                        }
                        function = sessionTailFunction.Function;
                        instructions = function.Instructions;
                        instructionPointer = 0;
                        break;
                    case OpCode.CallStream:
                        var streamSite = (CallSite)instruction.Data!;
                        var streamArguments = PopArguments(ref stack, streamSite.ArgumentCount);
                        stack.Push(InvokeCall(
                            currentProgram,
                            globals,
                            streamSite,
                            streamArguments,
                            [],
                            hasPipelineInput: false,
                            preserveStream: true));
                        break;
                    case OpCode.PipeCall:
                        var pipelineSite = (CallSite)instruction.Data!;
                        var pipelineArguments = PopArguments(ref stack, pipelineSite.ArgumentCount);
                        var pipelineInput = EnumeratePipelineInput(stack.Pop().ToObject());
                        stack.Push(InvokeCall(
                            currentProgram,
                            globals,
                            pipelineSite,
                            pipelineArguments,
                            pipelineInput,
                            hasPipelineInput: true, preserveStream: true));
                        break;
                    case OpCode.Return:
                        BeginTransfer(new PendingTransfer(
                            TransferKind.Return,
                            -1,
                            isEntryPoint ? result : stack.Pop(),
                            null,
                            null,
                            [],
                            0,
                            null), instructionIndex);
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown bytecode operation {instruction.Code}.");
                }
            }
            catch (Exception exception)
            {
                if (isEntryPoint && exception.Data[PartialPipelineOutputKey] is object?[] partialOutput)
                {
                    foreach (var value in partialOutput) AppendSuccessOutput(value);
                    exception.Data.Remove(PartialPipelineOutputKey);
                }
                BeginExceptionTransfer(exception, instructionIndex);
            }
            if (shouldReturn) return Complete(returnValue);
            if (escapedException is not null) ExceptionDispatchInfo.Capture(escapedException).Throw();
        }
        return Complete(result);
    }

    private static bool ImportsModule(BytecodeFunction function)
    {
        foreach (var instruction in function.Instructions)
        {
            if (instruction.Data is CallSite callSite &&
                callSite.Name.Equals("Import-Module", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private VmValue InvokeCall(
        BytecodeProgram callingProgram,
        VmValue[] callingGlobals,
        CallSite callSite,
        IReadOnlyList<object?> arguments,
        IEnumerable<object?> pipelineInput,
        bool hasPipelineInput,
        bool preserveStream)
    {
        _session.CancellationToken.ThrowIfCancellationRequested();
        if (_session.TryGetFunction(callSite.Name, out var registered))
        {
            if (hasPipelineInput && registered.Function.AcceptsPipelineInput)
            {
                return VmValue.FromObject(new PipelineStream(InvokeFunctionPipeline(
                    callingProgram,
                    callingGlobals,
                    registered,
                    arguments,
                    callSite.ParameterNames,
                    pipelineInput)));
            }
            if (hasPipelineInput)
            {
                arguments = [.. pipelineInput, .. arguments];
            }
            return ReferenceEquals(registered.Program, callingProgram)
                ? ExecuteFunction(callingProgram, registered.Function, arguments, callSite.ParameterNames)
                : InvokeRegistered(
                    callingProgram, callingGlobals, registered, arguments, callSite.ParameterNames);
        }
        SynchronizePreferenceVariables(callingProgram, callingGlobals);
        if (_session.TryInvokeCommand(
            callSite.Name,
            arguments,
            callSite.ParameterNames,
            pipelineInput,
            hasPipelineInput,
            out var commandResult))
        {
            if (preserveStream) return VmValue.FromObject(new PipelineStream(commandResult.Output));
            if (commandResult.Output is PipelineEnumerable)
            {
                return Materialize(
                    VmValue.FromObject(new PipelineStream(commandResult.Output)),
                    callingProgram,
                    callingGlobals);
            }
            var output = CollapseOutput(commandResult.Output);
            SynchronizeLastExitCode(callingProgram, callingGlobals);
            return VmValue.FromObject(output);
        }
        return VmValue.Null;
    }

    private IEnumerable<object?> InvokeFunctionPipeline(
        BytecodeProgram callingProgram,
        VmValue[] callingGlobals,
        SessionFunction registered,
        IReadOnlyList<object?> explicitArguments,
        IReadOnlyList<string?> explicitParameterNames,
        IEnumerable<object?> pipelineInput)
    {
        foreach (var pipelineValue in pipelineInput)
        {
            _session.CancellationToken.ThrowIfCancellationRequested();
            if (!PipelineParameterBinder.TryBind(
                "function",
                registered.Function.Name,
                registered.Function.BindingTable,
                explicitArguments,
                explicitParameterNames,
                hasPipelineInput: true,
                pipelineValue,
                out var arguments,
                out var parameterNames,
                out _,
                out var error))
            {
                _session.ReportError(error!);
                continue;
            }
            var result = ReferenceEquals(registered.Program, callingProgram)
                ? ExecuteFunction(callingProgram, registered.Function, arguments, parameterNames)
                : InvokeRegistered(callingProgram, callingGlobals, registered, arguments, parameterNames);
            foreach (var output in EnumeratePipelineInput(result.ToObject()))
            {
                _session.CancellationToken.ThrowIfCancellationRequested();
                yield return output;
            }
        }
    }

    private void SynchronizeLastExitCode(BytecodeProgram program, VmValue[] globals)
    {
        for (var index = 0; index < program.Globals.Count; index++)
        {
            if (program.Globals[index].Name.Equals("$LASTEXITCODE", StringComparison.OrdinalIgnoreCase))
            {
                globals[index] = VmValue.FromObject(_session.GetVariable("$LASTEXITCODE"));
                return;
            }
        }
    }

    private void SynchronizePreferenceVariables(BytecodeProgram program, VmValue[] globals)
    {
        for (var index = 0; index < program.Globals.Count; index++)
        {
            var metadata = program.Globals[index];
            if (metadata.Name.Equals("$ErrorActionPreference", StringComparison.OrdinalIgnoreCase))
            {
                _session.SetVariable(metadata.Name, globals[index].ToObject(), metadata.Type, metadata.IsExplicitlyTyped);
            }
        }
    }

    private void AppendSuccessOutput(object? value)
    {
        AppendOutput(_successOutput, value);
    }

    private static void AppendOutput(List<object?> output, object? value)
    {
        switch (value)
        {
            case null:
                return;
            case string:
                output.Add(value);
                return;
            case IEnumerable enumerable:
                output.AddRange(enumerable.Cast<object?>());
                return;
            default:
                output.Add(value);
                return;
        }
    }

    private VmValue InvokeRegistered(
        BytecodeProgram callingProgram,
        VmValue[] callingGlobals,
        SessionFunction registered,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames)
    {
        _globalState.Flush(callingProgram, callingGlobals);
        if (_session.IsActiveScope(registered.Owner))
        {
            var sameScopeMachine = new VirtualMachine(registered.Program, _session, null, _globalState);
            var sameScopeResult = sameScopeMachine.ExecuteFunction(
                registered.Program, registered.Function, arguments, parameterNames);
            _globalState.Flush(registered.Program, sameScopeMachine._globals);
            _session.SynchronizeExportedVariables(registered.Owner);
            _globalState.Reload(callingProgram, callingGlobals);
            return sameScopeResult;
        }

        _globalState.Commit();
        VmValue result;
        using (var scope = _session.EnterScope(registered.Owner))
        {
            var machine = new VirtualMachine(registered.Program, _session);
            result = machine.ExecuteFunction(
                registered.Program, registered.Function, arguments, parameterNames);
            machine._globalState.Flush(registered.Program, machine._globals);
            machine._globalState.Commit();
        }
        _session.SynchronizeExportedVariables(registered.Owner);
        _globalState.Reload(callingProgram, callingGlobals);
        return result;
    }

    private static IEnumerable<object?> EnumeratePipelineInput(object? value) => value switch
    {
        null => [],
        PipelineStream stream => stream.Values,
        string => [value],
        IEnumerable enumerable => enumerable.Cast<object?>(),
        _ => [value],
    };

    private static object? CollapseOutput(IEnumerable<object?> output)
    {
        var values = output as object?[] ?? output.ToArray();
        return values.Length switch
        {
            0 => null,
            1 => values[0],
            _ => values,
        };
    }

    private VmValue Materialize(VmValue value, BytecodeProgram program, VmValue[] globals)
    {
        if (value.ToObject() is not PipelineStream stream) return value;
        var output = new List<object?>();
        try
        {
            foreach (var item in stream.Values) AppendOutput(output, item);
            return VmValue.FromObject(CollapseOutput(output));
        }
        catch (Exception exception)
        {
            if (output.Count != 0) exception.Data[PartialPipelineOutputKey] = output.ToArray();
            throw;
        }
        finally
        {
            SynchronizeLastExitCode(program, globals);
        }
    }

    private bool BindArguments(
        BytecodeFunction function,
        VmValue[] locals,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames)
    {
        var nextPositional = 0;
        Span<bool> supplied = function.ParameterNames.Count <= 128
            ? stackalloc bool[function.ParameterNames.Count]
            : new bool[function.ParameterNames.Count];
        for (var index = 0; index < arguments.Count; index++)
        {
            var suppliedName = index < parameterNames.Count ? parameterNames[index] : null;
            var slot = suppliedName is null ? nextPositional++ : FindParameter(function, suppliedName);
            if ((uint)slot >= (uint)function.ParameterNames.Count)
            {
                throw RuntimeErrorFactory.Binding(suppliedName is null
                    ? $"Function '{function.Name}' received too many positional arguments."
                    : slot == -2
                        ? $"Parameter name '{suppliedName}' is ambiguous for function '{function.Name}'."
                        : $"Function '{function.Name}' has no parameter named '{suppliedName}'.");
            }
            if (supplied[slot])
            {
                throw RuntimeErrorFactory.Binding(
                    $"Parameter '{function.ParameterNames[slot]}' is specified more than once.");
            }
            if (!PowerShellValueConverter.TryConvert(
                arguments[index], function.ParameterTypes[slot], out var converted))
            {
                throw RuntimeErrorFactory.Binding(PowerShellValueConverter.CreateBindingError(
                    "function",
                    function.Name,
                    function.ParameterNames[slot],
                    arguments[index],
                    function.ParameterTypes[slot]));
            }
            locals[slot] = VmValue.FromObject(converted);
            supplied[slot] = true;
        }
        for (var slot = 0; slot < function.ParameterNames.Count; slot++)
        {
            if (function.ParameterSuppliedSlots[slot] >= 0)
            {
                locals[function.ParameterSuppliedSlots[slot]] = VmValue.FromBoolean(supplied[slot]);
            }
            if (supplied[slot] && function.ParameterValidations[slot].Count != 0 &&
                !ParameterValidator.TryValidate(
                "function",
                function.Name,
                function.ParameterNames[slot],
                locals[slot].ToObject(),
                function.ParameterValidations[slot],
                out var validationError))
            {
                throw RuntimeErrorFactory.Binding(validationError!);
            }
        }
        string? selectedSetName = null;
        if (function.ParameterSetNames.Count != 0)
        {
            var resolution = ParameterSetResolver.Resolve(
                function.ParameterSetNames,
                function.ParameterSets,
                function.MandatoryParameters,
                supplied,
                function.DefaultParameterSetName,
                out selectedSetName);
            if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
            {
                throw RuntimeErrorFactory.Binding(resolution == ParameterSetResolution.NoMatch
                    ? $"Arguments do not match any parameter set for function '{function.Name}'."
                    : $"Parameter set cannot be resolved for function '{function.Name}' using the specified arguments.");
            }
        }
        for (var slot = 0; slot < function.ParameterNames.Count; slot++)
        {
            var mandatory = function.MandatoryParameters[slot] || selectedSetName is not null &&
                ParameterSetResolver.IsMandatory(
                    slot, selectedSetName, function.ParameterSets, function.MandatoryParameters);
            if (!mandatory || supplied[slot])
            {
                continue;
            }
            throw RuntimeErrorFactory.Binding(
                $"Missing mandatory parameter '{function.ParameterNames[slot]}' for function '{function.Name}'.");
        }
        for (var slot = 0; slot < function.ParameterNames.Count; slot++)
        {
            if (!supplied[slot] && PowerShellValueConverter.TryConvert(
                null, function.ParameterTypes[slot], out var omittedValue))
            {
                locals[slot] = VmValue.FromObject(omittedValue);
            }
        }
        return true;
    }

    private static int FindParameter(BytecodeFunction function, string name)
    {
        var suppliedName = name.AsSpan();
        while (suppliedName.Length != 0 && suppliedName[0] is '$' or '-') suppliedName = suppliedName[1..];
        for (var index = 0; index < function.ParameterNames.Count; index++)
        {
            var canonicalName = function.ParameterNames[index].AsSpan();
            while (canonicalName.Length != 0 && canonicalName[0] is '$' or '-') canonicalName = canonicalName[1..];
            if (canonicalName.Equals(suppliedName, StringComparison.OrdinalIgnoreCase)) return index;
            foreach (var alias in function.ParameterAliases[index])
            {
                if (alias.AsSpan().Equals(suppliedName, StringComparison.OrdinalIgnoreCase)) return index;
            }
        }
        var candidate = -1;
        for (var index = 0; index < function.ParameterNames.Count; index++)
        {
            var canonicalName = function.ParameterNames[index].AsSpan();
            while (canonicalName.Length != 0 && canonicalName[0] is '$' or '-') canonicalName = canonicalName[1..];
            if (canonicalName.StartsWith(suppliedName, StringComparison.OrdinalIgnoreCase))
            {
                if (candidate >= 0 && candidate != index) return -2;
                candidate = index;
            }
            foreach (var alias in function.ParameterAliases[index])
            {
                if (!alias.AsSpan().StartsWith(suppliedName, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate >= 0 && candidate != index) return -2;
                candidate = index;
            }
        }
        return candidate;
    }

    private static object?[] PopArguments(ref VmStack stack, int count)
    {
        var arguments = new object?[count];
        for (var index = count - 1; index >= 0; index--) arguments[index] = stack.Pop().ToObject();
        return arguments;
    }

    private static Hashtable BuildHashtable(ref VmStack stack, IReadOnlyList<string> keys)
    {
        var values = PopArguments(ref stack, keys.Count);
        var result = new Hashtable(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < keys.Count; index++) result[keys[index]] = values[index];
        return result;
    }

    private static object? GetIndex(object? receiver, object? index) => receiver switch
    {
        Array array => array.GetValue(Convert.ToInt32(index, System.Globalization.CultureInfo.InvariantCulture)),
        IList list => list[Convert.ToInt32(index, System.Globalization.CultureInfo.InvariantCulture)],
        IDictionary dictionary when index is not null => dictionary[index],
        string text => text[Convert.ToInt32(index, System.Globalization.CultureInfo.InvariantCulture)].ToString(),
        _ => null,
    };

    private static object? GetMember(object? receiver, string name, bool isStatic)
    {
        var type = isStatic ? receiver as Type : receiver?.GetType();
        var flags = BindingFlags.Public | BindingFlags.IgnoreCase |
            (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        return type?.GetProperty(name, flags)?.GetValue(isStatic ? null : receiver);
    }

    private static object? InvokeBestMethod(object? receiver, MemberCallSite site, object?[] arguments)
    {
        var type = site.IsStatic ? receiver as Type : receiver?.GetType();
        if (type is null) return null;
        var flags = BindingFlags.Public | BindingFlags.IgnoreCase |
            (site.IsStatic ? BindingFlags.Static : BindingFlags.Instance);
        foreach (var method in type.GetMethods(flags).Where(method =>
            method.Name.Equals(site.Name, StringComparison.OrdinalIgnoreCase) &&
            method.GetParameters().Length == arguments.Length))
        {
            try
            {
                var parameters = method.GetParameters();
                var converted = arguments.Select((argument, index) =>
                    ConvertValue(argument, parameters[index].ParameterType)).ToArray();
                try
                {
                    return method.Invoke(site.IsStatic ? null : receiver, converted);
                }
                catch (TargetInvocationException exception) when (exception.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                    throw;
                }
            }
            catch (ArgumentException) { }
            catch (InvalidCastException) { }
            catch (FormatException) { }
        }
        throw new MissingMethodException(type.FullName, site.Name);
    }

    private static VmValue ApplyUnary(VmValue value, BytecodeUnaryOperator operation) => operation switch
    {
        BytecodeUnaryOperator.Identity => value,
        BytecodeUnaryOperator.Negate => VmValue.FromInteger(checked(-value.Integer)),
        _ => throw new InvalidOperationException($"Unknown unary operation {operation}."),
    };

    private static VmValue ApplyBinary(VmValue left, BytecodeBinaryOperator operation, VmValue right)
    {
        if (operation is BytecodeBinaryOperator.Equal or BytecodeBinaryOperator.NotEqual)
        {
            var equal = left.Equals(right);
            return VmValue.FromBoolean(operation == BytecodeBinaryOperator.Equal ? equal : !equal);
        }
        if (operation == BytecodeBinaryOperator.And) return VmValue.FromBoolean(left.IsTrue() && right.IsTrue());
        if (operation == BytecodeBinaryOperator.Or) return VmValue.FromBoolean(left.IsTrue() || right.IsTrue());
        if (left.Object is string leftString && right.Object is string rightString)
        {
            if (operation == BytecodeBinaryOperator.Add) return VmValue.FromObject(string.Concat(leftString, rightString));
            var comparison = string.Compare(leftString, rightString, StringComparison.OrdinalIgnoreCase);
            return operation switch
            {
                BytecodeBinaryOperator.Less => VmValue.FromBoolean(comparison < 0),
                BytecodeBinaryOperator.LessOrEqual => VmValue.FromBoolean(comparison <= 0),
                BytecodeBinaryOperator.Greater => VmValue.FromBoolean(comparison > 0),
                BytecodeBinaryOperator.GreaterOrEqual => VmValue.FromBoolean(comparison >= 0),
                BytecodeBinaryOperator.Match => VmValue.FromBoolean(
                    System.Text.RegularExpressions.Regex.IsMatch(leftString, rightString)),
                _ => VmValue.Null,
            };
        }
        var leftInteger = left.Integer;
        var rightInteger = right.Integer;
        return operation switch
        {
            BytecodeBinaryOperator.Add => VmValue.FromInteger(checked(leftInteger + rightInteger)),
            BytecodeBinaryOperator.Subtract => VmValue.FromInteger(checked(leftInteger - rightInteger)),
            BytecodeBinaryOperator.Multiply => VmValue.FromInteger(checked(leftInteger * rightInteger)),
            BytecodeBinaryOperator.Divide => VmValue.FromInteger(leftInteger / rightInteger),
            BytecodeBinaryOperator.Less => VmValue.FromBoolean(leftInteger < rightInteger),
            BytecodeBinaryOperator.LessOrEqual => VmValue.FromBoolean(leftInteger <= rightInteger),
            BytecodeBinaryOperator.Greater => VmValue.FromBoolean(leftInteger > rightInteger),
            BytecodeBinaryOperator.GreaterOrEqual => VmValue.FromBoolean(leftInteger >= rightInteger),
            BytecodeBinaryOperator.Range => VmValue.FromObject(CreateRange(leftInteger, rightInteger)),
            _ => throw new InvalidOperationException($"Unknown binary operation {operation}."),
        };
    }

    private static object?[] CreateRange(long start, long end)
    {
        var length = checked((int)(Math.Abs(checked(end - start)) + 1));
        var step = start <= end ? 1L : -1L;
        return Enumerable.Range(0, length).Select(index => (object?)(start + index * step)).ToArray();
    }

    private static object? ConvertValue(object? value, Type type)
    {
        if (value is null || type.IsInstanceOfType(value)) return value;
        try
        {
            if (type.IsEnum)
            {
                return Enum.Parse(type, Convert.ToString(value,
                    System.Globalization.CultureInfo.InvariantCulture)!, ignoreCase: true);
            }
            return Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidCastException(
                $"Cannot convert value '{value}' to type '{type.FullName}'.", exception);
        }
    }

    private enum TransferKind : byte
    {
        Jump,
        Return,
        Exception,
    }

    private sealed record PendingTransfer(
        TransferKind Kind,
        int Target,
        VmValue Value,
        Exception? Exception,
        BytecodeCatchClause? CatchClause,
        int[] FinallyTargets,
        int NextFinally,
        PendingTransfer? Parent);

    private sealed record CaughtExceptionContext(
        BytecodeCatchClause Clause,
        ScriptThrowException Exception);

    private sealed record PredicateExecutionContext(
        int Start,
        int End,
        PredicateVariableSlot[] Slots,
        VmValue[] SavedValues,
        VmValue[] Locals,
        VmValue[] Globals,
        List<object?> Output)
    {
        public bool Contains(int instruction) => instruction >= Start && instruction < End;
    }

    private enum VmValueKind : byte
    {
        Null,
        Integer,
        Boolean,
        Object,
    }

    private readonly struct VmValue : IEquatable<VmValue>
    {
        private readonly long _integer;
        private readonly object? _object;
        private readonly VmValueKind _kind;

        private VmValue(VmValueKind kind, long integer = 0, object? value = null)
        {
            _kind = kind;
            _integer = integer;
            _object = value;
        }

        public static VmValue Null => default;
        public long Integer => _kind is VmValueKind.Integer or VmValueKind.Boolean
            ? _integer
            : (long)_object!;
        public object? Object => _kind == VmValueKind.Object ? _object : null;

        public static VmValue FromInteger(long value) => new(VmValueKind.Integer, value);
        public static VmValue FromBoolean(bool value) => new(VmValueKind.Boolean, value ? 1 : 0);

        public static VmValue FromObject(object? value) => value switch
        {
            null => Null,
            long integer => FromInteger(integer),
            int integer => FromInteger(integer),
            bool boolean => FromBoolean(boolean),
            _ => new VmValue(VmValueKind.Object, value: value),
        };

        public object? ToObject() => _kind switch
        {
            VmValueKind.Null => null,
            VmValueKind.Integer => _integer,
            VmValueKind.Boolean => _integer != 0,
            _ => _object,
        };

        public bool TryConvert(TypeSymbol targetType, out VmValue converted)
        {
            if (targetType == TypeSymbol.Any || targetType.ClrType == typeof(object) ||
                targetType.ClrType == typeof(long) && _kind == VmValueKind.Integer ||
                targetType.ClrType == typeof(bool) && _kind == VmValueKind.Boolean)
            {
                converted = this;
                return true;
            }
            if (targetType.ClrType == typeof(bool) && _kind == VmValueKind.Integer)
            {
                converted = FromBoolean(_integer != 0);
                return true;
            }
            if (PowerShellValueConverter.TryConvert(ToObject(), targetType, out var value))
            {
                converted = FromObject(value);
                return true;
            }
            converted = Null;
            return false;
        }

        public bool IsTrue() => _kind switch
        {
            VmValueKind.Null => false,
            VmValueKind.Boolean => _integer != 0,
            VmValueKind.Integer => _integer != 0,
            _ => PowerShellValueConverter.IsTrue(_object),
        };

        public bool Equals(VmValue other) => _kind == other._kind && _kind switch
        {
            VmValueKind.Null => true,
            VmValueKind.Integer or VmValueKind.Boolean => _integer == other._integer,
            _ => Equals(_object, other._object),
        };

        public override bool Equals(object? obj) => obj is VmValue other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_kind, _integer, _object);
    }

    private sealed class SharedGlobalState(EvaluationSession session)
    {
        private readonly Dictionary<BytecodeProgram, VmValue[]> _programGlobals =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, VmValue> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, VariableOperand> _metadata = new(StringComparer.OrdinalIgnoreCase);

        public VmValue[] GetGlobals(BytecodeProgram program)
        {
            if (_programGlobals.TryGetValue(program, out var globals)) return globals;
            globals = new VmValue[program.Globals.Count];
            for (var index = 0; index < globals.Length; index++)
            {
                var metadata = program.Globals[index];
                if (!_values.TryGetValue(metadata.Name, out var value))
                {
                    value = VmValue.FromObject(session.GetVariable(metadata.Name));
                    _values.Add(metadata.Name, value);
                }
                globals[index] = value;
                MergeMetadata(metadata);
            }
            _programGlobals.Add(program, globals);
            return globals;
        }

        public void Flush(BytecodeProgram program, VmValue[] globals)
        {
            for (var index = 0; index < program.Globals.Count; index++)
            {
                var metadata = program.Globals[index];
                _values[metadata.Name] = globals[index];
                MergeMetadata(metadata);
            }
        }

        public void Reload(BytecodeProgram program, VmValue[] globals)
        {
            for (var index = 0; index < program.Globals.Count; index++)
            {
                globals[index] = _values[program.Globals[index].Name];
            }
        }

        public void Commit()
        {
            foreach (var (name, value) in _values)
            {
                var metadata = _metadata[name];
                session.SetVariable(name, value.ToObject(), metadata.Type, metadata.IsExplicitlyTyped);
            }
        }

        private void MergeMetadata(VariableOperand metadata)
        {
            if (!_metadata.TryGetValue(metadata.Name, out var existing) || metadata.IsExplicitlyTyped ||
                existing.Type == TypeSymbol.Any && metadata.Type != TypeSymbol.Any)
            {
                _metadata[metadata.Name] = metadata;
            }
        }
    }

    private struct VmStack
    {
        private VmValue[] _values;
        private int _count;

        public VmStack(int capacity)
        {
            _values = new VmValue[capacity];
        }

        public void Push(VmValue value) => _values[_count++] = value;

        public VmValue Pop()
        {
            return _values[--_count];
        }

        public VmValue Peek() => _values[_count - 1];

        public void Clear() => _count = 0;

        public void EnsureCapacity(int capacity)
        {
            if (_values.Length < capacity) Array.Resize(ref _values, capacity);
        }

        public bool RebindTailArguments(
            BytecodeFunction function,
            VmValue[] locals,
            IReadOnlyList<string?> parameterNames,
            int argumentCount,
            out string? error)
        {
            Array.Clear(locals);
            var firstArgument = _count - argumentCount;
            var nextPositional = 0;
            Span<bool> supplied = function.ParameterNames.Count <= 128
                ? stackalloc bool[function.ParameterNames.Count]
                : new bool[function.ParameterNames.Count];
            for (var index = 0; index < argumentCount; index++)
            {
                var suppliedName = index < parameterNames.Count ? parameterNames[index] : null;
                var slot = suppliedName is null ? nextPositional++ : FindParameter(function, suppliedName);
                if ((uint)slot >= (uint)function.ParameterNames.Count)
                {
                    _count = firstArgument;
                    error = suppliedName is null
                        ? $"Function '{function.Name}' received too many positional arguments."
                        : slot == -2
                            ? $"Parameter name '{suppliedName}' is ambiguous for function '{function.Name}'."
                            : $"Function '{function.Name}' has no parameter named '{suppliedName}'.";
                    return false;
                }
                if (supplied[slot])
                {
                    _count = firstArgument;
                    error = $"Parameter '{function.ParameterNames[slot]}' is specified more than once.";
                    return false;
                }
                var argument = _values[firstArgument + index];
                if (!argument.TryConvert(function.ParameterTypes[slot], out var converted))
                {
                    _count = firstArgument;
                    error = PowerShellValueConverter.CreateBindingError(
                        "function",
                        function.Name,
                        function.ParameterNames[slot],
                        argument.ToObject(),
                        function.ParameterTypes[slot]);
                    return false;
                }
                locals[slot] = converted;
                supplied[slot] = true;
            }
            for (var slot = 0; slot < function.ParameterNames.Count; slot++)
            {
                if (function.ParameterSuppliedSlots[slot] >= 0)
                {
                    locals[function.ParameterSuppliedSlots[slot]] = VmValue.FromBoolean(supplied[slot]);
                }
                if (supplied[slot] && function.ParameterValidations[slot].Count != 0 &&
                    !ParameterValidator.TryValidate(
                    "function",
                    function.Name,
                    function.ParameterNames[slot],
                    locals[slot].ToObject(),
                    function.ParameterValidations[slot],
                    out error))
                {
                    _count = firstArgument;
                    return false;
                }
            }
            _count = firstArgument;
            string? selectedSetName = null;
            if (function.ParameterSetNames.Count != 0)
            {
                var resolution = ParameterSetResolver.Resolve(
                    function.ParameterSetNames,
                    function.ParameterSets,
                    function.MandatoryParameters,
                    supplied,
                    function.DefaultParameterSetName,
                    out selectedSetName);
                if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
                {
                    error = resolution == ParameterSetResolution.NoMatch
                        ? $"Arguments do not match any parameter set for function '{function.Name}'."
                        : $"Parameter set cannot be resolved for function '{function.Name}' using the specified arguments.";
                    return false;
                }
            }
            for (var slot = 0; slot < function.ParameterNames.Count; slot++)
            {
                var mandatory = function.MandatoryParameters[slot] || selectedSetName is not null &&
                    ParameterSetResolver.IsMandatory(
                        slot, selectedSetName, function.ParameterSets, function.MandatoryParameters);
                if (!mandatory || supplied[slot])
                {
                    continue;
                }
                error = $"Missing mandatory parameter '{function.ParameterNames[slot]}' " +
                    $"for function '{function.Name}'.";
                return false;
            }
            for (var slot = 0; slot < function.ParameterNames.Count; slot++)
            {
                if (!supplied[slot] && PowerShellValueConverter.TryConvert(
                    null, function.ParameterTypes[slot], out var omittedValue))
                {
                    locals[slot] = VmValue.FromObject(omittedValue);
                }
            }
            error = null;
            return true;
        }
    }
}
