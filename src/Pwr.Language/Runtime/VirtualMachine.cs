using System.Collections;
using System.Reflection;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Executes lowered instructions against persistent session state.</summary>
internal sealed class VirtualMachine
{
    private readonly BytecodeProgram _program;
    private readonly EvaluationSession _session;
    private readonly VmValue[] _globals;
    private readonly List<object?> _successOutput = [];
    private readonly NumericInterpreterProgram? _numericProgram;
    private readonly int _maximumLocalCount;
    private readonly int _maximumInstructionCount;

    public IReadOnlyList<object?> SuccessOutput => _successOutput;

    public VirtualMachine(
        BytecodeProgram program,
        EvaluationSession session,
        NumericInterpreterProgram? numericProgram = null)
    {
        _program = program;
        _session = session;
        _numericProgram = numericProgram;
        _maximumLocalCount = program.Functions.Count == 0
            ? program.EntryPoint.LocalCount
            : Math.Max(program.EntryPoint.LocalCount, program.Functions.Values.Max(item => item.LocalCount));
        _maximumInstructionCount = program.Functions.Count == 0
            ? program.EntryPoint.Instructions.Length
            : Math.Max(
                program.EntryPoint.Instructions.Length,
                program.Functions.Values.Max(item => item.Instructions.Length));
        _globals = new VmValue[program.Globals.Count];
        for (var index = 0; index < _globals.Length; index++)
        {
            _globals[index] = VmValue.FromObject(session.GetVariable(program.Globals[index].Name));
        }
    }

    public object? Execute()
    {
        _session.RegisterFunctions(_program);
        var numericProgram = _numericProgram;
        if (numericProgram is null)
        {
            _ = NumericBytecodeInterpreter.TryCompile(_program, out numericProgram);
        }
        if (numericProgram is not null)
        {
            return NumericBytecodeInterpreter.Execute(
                _program, numericProgram, _session, _successOutput);
        }
        var result = ExecuteFunction(_program.EntryPoint, [], [], isEntryPoint: true);
        FlushGlobals();
        return result.ToObject();
    }

    private VmValue ExecuteFunction(
        BytecodeFunction function,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        bool isEntryPoint = false)
    {
        var locals = new VmValue[_maximumLocalCount];
        if (!BindArguments(function, locals, arguments, parameterNames)) return VmValue.Null;
        var instructions = function.Instructions;
        var stack = new VmStack(Math.Max(_maximumInstructionCount, 8));
        var result = VmValue.Null;
        var instructionPointer = 0;
        var cancellationToken = _session.CancellationToken;
        while ((uint)instructionPointer < (uint)instructions.Length)
        {
            var instruction = instructions[instructionPointer++];
            switch (instruction.Code)
            {
                case OpCode.PushConstant:
                    stack.Push(VmValue.FromObject(instruction.Data));
                    break;
                case OpCode.LoadGlobal:
                    stack.Push(_globals[instruction.Operand]);
                    break;
                case OpCode.StoreGlobal:
                    _globals[instruction.Operand] = stack.Pop();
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
                    result = Materialize(stack.Pop());
                    if (isEntryPoint) AppendSuccessOutput(result.ToObject());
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
                        _session.ReportError(PowerShellValueConverter.CreateBindingError(
                            "function", function.Name, conversionSite.Name, unconverted, conversionSite.Type));
                        return VmValue.Null;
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
                case OpCode.EnumeratorMoveNext:
                    stack.Push(VmValue.FromBoolean(
                        stack.Pop().ToObject() is IEnumerator enumerator && enumerator.MoveNext()));
                    break;
                case OpCode.EnumeratorCurrent:
                    stack.Push(VmValue.FromObject((stack.Pop().ToObject() as IEnumerator)?.Current));
                    break;
                case OpCode.Jump:
                    if (instruction.Operand < instructionPointer && cancellationToken.CanBeCanceled)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    instructionPointer = instruction.Operand;
                    break;
                case OpCode.JumpIfFalse:
                    if (!stack.Pop().IsTrue()) instructionPointer = instruction.Operand;
                    break;
                case OpCode.Call:
                    var callSite = (CallSite)instruction.Data!;
                    var callArguments = PopArguments(ref stack, callSite.ArgumentCount);
                    stack.Push(InvokeCall(callSite, callArguments, [], hasPipelineInput: false, preserveStream: false));
                    break;
                case OpCode.TailCall:
                    var tailCallSite = (CallSite)instruction.Data!;
                    if (!_program.Functions.TryGetValue(tailCallSite.Name, out var tailFunction))
                    {
                        throw new InvalidOperationException(
                            $"Tail-call target '{tailCallSite.Name}' is not part of the current bytecode program.");
                    }
                    if (!stack.RebindTailArguments(
                        tailFunction,
                        locals,
                        tailCallSite.ParameterNames,
                        tailCallSite.ArgumentCount,
                        out var bindingError))
                    {
                        _session.ReportError(bindingError!);
                        return VmValue.Null;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    function = tailFunction;
                    instructions = function.Instructions;
                    instructionPointer = 0;
                    break;
                case OpCode.CallStream:
                    var streamSite = (CallSite)instruction.Data!;
                    var streamArguments = PopArguments(ref stack, streamSite.ArgumentCount);
                    stack.Push(InvokeCall(
                        streamSite, streamArguments, [], hasPipelineInput: false, preserveStream: true));
                    break;
                case OpCode.PipeCall:
                    var pipelineSite = (CallSite)instruction.Data!;
                    var pipelineArguments = PopArguments(ref stack, pipelineSite.ArgumentCount);
                    var pipelineInput = EnumeratePipelineInput(stack.Pop().ToObject());
                    stack.Push(InvokeCall(
                        pipelineSite, pipelineArguments, pipelineInput,
                        hasPipelineInput: true, preserveStream: true));
                    break;
                case OpCode.Return:
                    return isEntryPoint ? result : stack.Pop();
                default:
                    throw new InvalidOperationException($"Unknown bytecode operation {instruction.Code}.");
            }
        }
        return result;
    }

    private VmValue InvokeCall(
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
                    registered,
                    arguments,
                    callSite.ParameterNames,
                    pipelineInput)));
            }
            if (hasPipelineInput)
            {
                arguments = [.. pipelineInput, .. arguments];
            }
            return ReferenceEquals(registered.Program, _program)
                ? ExecuteFunction(registered.Function, arguments, callSite.ParameterNames)
                : InvokeRegistered(registered, arguments, callSite.ParameterNames);
        }
        if (_session.TryInvokeCommand(
            callSite.Name,
            arguments,
            callSite.ParameterNames,
            pipelineInput,
            hasPipelineInput,
            out var commandResult))
        {
            if (preserveStream) return VmValue.FromObject(new PipelineStream(commandResult.Output));
            var output = CollapseOutput(commandResult.Output);
            SynchronizeLastExitCode();
            return VmValue.FromObject(output);
        }
        return VmValue.Null;
    }

    private IEnumerable<object?> InvokeFunctionPipeline(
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
            var result = ReferenceEquals(registered.Program, _program)
                ? ExecuteFunction(registered.Function, arguments, parameterNames)
                : InvokeRegistered(registered, arguments, parameterNames);
            foreach (var output in EnumeratePipelineInput(result.ToObject()))
            {
                _session.CancellationToken.ThrowIfCancellationRequested();
                yield return output;
            }
        }
    }

    private void SynchronizeLastExitCode()
    {
        for (var index = 0; index < _program.Globals.Count; index++)
        {
            if (_program.Globals[index].Name.Equals("$LASTEXITCODE", StringComparison.OrdinalIgnoreCase))
            {
                _globals[index] = VmValue.FromObject(_session.GetVariable("$LASTEXITCODE"));
                return;
            }
        }
    }

    private void AppendSuccessOutput(object? value)
    {
        switch (value)
        {
            case null:
                return;
            case string:
                _successOutput.Add(value);
                return;
            case IEnumerable enumerable:
                _successOutput.AddRange(enumerable.Cast<object?>());
                return;
            default:
                _successOutput.Add(value);
                return;
        }
    }

    private VmValue InvokeRegistered(
        SessionFunction registered,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames)
    {
        var machine = new VirtualMachine(registered.Program, _session);
        var result = machine.ExecuteFunction(registered.Function, arguments, parameterNames);
        machine.FlushGlobals();
        return result;
    }

    private void FlushGlobals()
    {
        for (var index = 0; index < _globals.Length; index++)
        {
            var metadata = _program.Globals[index];
            _session.SetVariable(
                metadata.Name,
                _globals[index].ToObject(),
                metadata.Type,
                metadata.IsExplicitlyTyped);
        }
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

    private VmValue Materialize(VmValue value)
    {
        if (value.ToObject() is not PipelineStream stream) return value;
        var materialized = VmValue.FromObject(CollapseOutput(stream.Values));
        SynchronizeLastExitCode();
        return materialized;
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
            if ((uint)slot < (uint)function.ParameterNames.Count)
            {
                if (!PowerShellValueConverter.TryConvert(
                    arguments[index], function.ParameterTypes[slot], out var converted))
                {
                    _session.ReportError(PowerShellValueConverter.CreateBindingError(
                        "function",
                        function.Name,
                        function.ParameterNames[slot],
                        arguments[index],
                        function.ParameterTypes[slot]));
                    return false;
                }
                locals[slot] = VmValue.FromObject(converted);
                supplied[slot] = true;
            }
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
                _session.ReportError(validationError!);
                return false;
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
                _session.ReportError(resolution == ParameterSetResolution.NoMatch
                    ? $"Arguments do not match any parameter set for function '{function.Name}'."
                    : $"Parameter set cannot be resolved for function '{function.Name}' using the specified arguments.");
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
            _session.ReportError(
                $"Missing mandatory parameter '{function.ParameterNames[slot]}' for function '{function.Name}'.");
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
        return -1;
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
                return method.Invoke(site.IsStatic ? null : receiver, converted);
            }
            catch (ArgumentException) { }
            catch (InvalidCastException) { }
            catch (FormatException) { }
        }
        return null;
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
        if (type.IsEnum)
        {
            return Enum.Parse(type, Convert.ToString(value,
                System.Globalization.CultureInfo.InvariantCulture)!, ignoreCase: true);
        }
        return Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture);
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
            VmValueKind.Object when _object is string text => text.Length != 0,
            _ => true,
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

    private struct VmStack
    {
        private readonly VmValue[] _values;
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
                if ((uint)slot < (uint)function.ParameterNames.Count)
                {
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
