using System.Runtime.CompilerServices;

namespace Pwr.Language.Runtime;

/// <summary>Translates stack bytecode to a compact register form interpreted without code generation.</summary>
internal static class NumericBytecodeInterpreter
{
    public static bool TryCompile(BytecodeProgram program, out NumericInterpreterProgram? result)
    {
        if (program.Functions.Count != 0 ||
            program.Globals.Any(variable => variable.Type.ClrType != typeof(long)))
        {
            result = null;
            return false;
        }

        var source = program.EntryPoint.Instructions;
        var instructions = new List<NumericInstruction>();
        var operands = new List<NumericOperand>();
        var sourceToTarget = new int[source.Length + 1];
        var jumps = new List<(int Instruction, int SourceTarget)>();
        var temporaryCount = 0;
        for (var sourceIndex = 0; sourceIndex < source.Length; sourceIndex++)
        {
            sourceToTarget[sourceIndex] = instructions.Count;
            var instruction = source[sourceIndex];
            switch (instruction.Code)
            {
                case OpCode.PushConstant when NumericValue.TryFromConstant(instruction.Data, out var constant):
                    operands.Add(NumericOperand.Constant(constant));
                    break;
                case OpCode.LoadGlobal:
                    operands.Add(NumericOperand.Global(instruction.Operand));
                    break;
                case OpCode.StoreGlobal:
                    instructions.Add(new NumericInstruction(
                        NumericOpCode.StoreGlobal, instruction.Operand, Pop(operands)));
                    break;
                case OpCode.Duplicate:
                    operands.Add(operands[^1]);
                    break;
                case OpCode.Pop:
                    _ = Pop(operands);
                    break;
                case OpCode.SetResult:
                    instructions.Add(new NumericInstruction(NumericOpCode.SetResult, Left: Pop(operands)));
                    break;
                case OpCode.Unary:
                    var unaryTarget = temporaryCount++;
                    instructions.Add(new NumericInstruction(
                        NumericOpCode.Unary,
                        unaryTarget,
                        Pop(operands),
                        Unary: (BytecodeUnaryOperator)instruction.Operand));
                    operands.Add(NumericOperand.Temporary(unaryTarget));
                    break;
                case OpCode.Binary when
                    (BytecodeBinaryOperator)instruction.Operand is not (
                        BytecodeBinaryOperator.Match or BytecodeBinaryOperator.Range):
                    var right = Pop(operands);
                    var left = Pop(operands);
                    var binaryTarget = temporaryCount++;
                    instructions.Add(new NumericInstruction(
                        NumericOpCode.Binary,
                        binaryTarget,
                        left,
                        right,
                        (BytecodeBinaryOperator)instruction.Operand));
                    operands.Add(NumericOperand.Temporary(binaryTarget));
                    break;
                case OpCode.Jump:
                    jumps.Add((instructions.Count, instruction.Operand));
                    instructions.Add(new NumericInstruction(NumericOpCode.Jump));
                    break;
                case OpCode.JumpIfFalse:
                    jumps.Add((instructions.Count, instruction.Operand));
                    instructions.Add(new NumericInstruction(
                        NumericOpCode.JumpIfFalse, Left: Pop(operands)));
                    break;
                case OpCode.Return:
                    instructions.Add(new NumericInstruction(NumericOpCode.Return));
                    break;
                default:
                    result = null;
                    return false;
            }
        }
        sourceToTarget[^1] = instructions.Count;
        foreach (var jump in jumps)
        {
            instructions[jump.Instruction] = instructions[jump.Instruction] with
            {
                Operand = sourceToTarget[jump.SourceTarget],
            };
        }
        result = new NumericInterpreterProgram(instructions.ToArray(), temporaryCount);
        return true;
    }

    public static object? Execute(
        BytecodeProgram source,
        NumericInterpreterProgram program,
        EvaluationSession session,
        List<object?> successOutput)
    {
        var globals = new NumericValue[source.Globals.Count];
        for (var index = 0; index < globals.Length; index++)
        {
            globals[index] = NumericValue.Integer(Convert.ToInt64(
                session.GetVariable(source.Globals[index].Name) ?? 0L,
                System.Globalization.CultureInfo.InvariantCulture));
        }
        var temporaries = new NumericValue[program.TemporaryCount];
        var instructions = program.Instructions;
        var instructionPointer = 0;
        var result = NumericValue.Integer(0);
        var hasResult = false;
        var cancellationToken = session.CancellationToken;
        while ((uint)instructionPointer < (uint)instructions.Length)
        {
            ref readonly var instruction = ref instructions[instructionPointer++];
            switch (instruction.Code)
            {
                case NumericOpCode.StoreGlobal:
                    globals[instruction.Operand] = Read(instruction.Left, globals, temporaries);
                    break;
                case NumericOpCode.SetResult:
                    result = Read(instruction.Left, globals, temporaries);
                    hasResult = true;
                    successOutput.Add(result.BoxedValue);
                    break;
                case NumericOpCode.Unary:
                    temporaries[instruction.Operand] = ApplyUnary(
                        Read(instruction.Left, globals, temporaries), instruction.Unary);
                    break;
                case NumericOpCode.Binary:
                    temporaries[instruction.Operand] = ApplyBinary(
                        Read(instruction.Left, globals, temporaries),
                        instruction.Binary,
                        Read(instruction.Right, globals, temporaries));
                    break;
                case NumericOpCode.Jump:
                    if (instruction.Operand < instructionPointer && cancellationToken.CanBeCanceled)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    instructionPointer = instruction.Operand;
                    break;
                case NumericOpCode.JumpIfFalse:
                    if (!Read(instruction.Left, globals, temporaries).IsTrue)
                    {
                        instructionPointer = instruction.Operand;
                    }
                    break;
                case NumericOpCode.Return:
                    FlushGlobals(source, session, globals);
                    return hasResult ? result.BoxedValue : null;
            }
        }
        FlushGlobals(source, session, globals);
        return hasResult ? result.BoxedValue : null;
    }

    private static NumericOperand Pop(List<NumericOperand> operands)
    {
        var index = operands.Count - 1;
        var result = operands[index];
        operands.RemoveAt(index);
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static NumericValue Read(
        NumericOperand operand,
        NumericValue[] globals,
        NumericValue[] temporaries) => operand.Kind switch
        {
            NumericOperandKind.Constant => new NumericValue(operand.Value, operand.ValueKind),
            NumericOperandKind.Global => globals[operand.Index],
            NumericOperandKind.Temporary => temporaries[operand.Index],
            _ => throw new InvalidOperationException("Unknown numeric operand."),
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static NumericValue ApplyUnary(NumericValue value, BytecodeUnaryOperator operation) => operation switch
    {
        BytecodeUnaryOperator.Identity => value,
        BytecodeUnaryOperator.Negate => NumericValue.Integer(checked(-value.Value)),
        _ => throw new InvalidOperationException($"Unknown unary operation {operation}."),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static NumericValue ApplyBinary(
        NumericValue left,
        BytecodeBinaryOperator operation,
        NumericValue right) => operation switch
        {
            BytecodeBinaryOperator.Add => NumericValue.Integer(checked(left.Value + right.Value)),
            BytecodeBinaryOperator.Subtract => NumericValue.Integer(checked(left.Value - right.Value)),
            BytecodeBinaryOperator.Multiply => NumericValue.Integer(checked(left.Value * right.Value)),
            BytecodeBinaryOperator.Divide => NumericValue.Integer(left.Value / right.Value),
            BytecodeBinaryOperator.Equal => NumericValue.Boolean(left.Equals(right)),
            BytecodeBinaryOperator.NotEqual => NumericValue.Boolean(!left.Equals(right)),
            BytecodeBinaryOperator.And => NumericValue.Boolean(left.IsTrue && right.IsTrue),
            BytecodeBinaryOperator.Or => NumericValue.Boolean(left.IsTrue || right.IsTrue),
            BytecodeBinaryOperator.Less => NumericValue.Boolean(left.Value < right.Value),
            BytecodeBinaryOperator.LessOrEqual => NumericValue.Boolean(left.Value <= right.Value),
            BytecodeBinaryOperator.Greater => NumericValue.Boolean(left.Value > right.Value),
            BytecodeBinaryOperator.GreaterOrEqual => NumericValue.Boolean(left.Value >= right.Value),
            _ => throw new InvalidOperationException($"Unknown numeric binary operation {operation}."),
        };

    private static void FlushGlobals(
        BytecodeProgram program,
        EvaluationSession session,
        NumericValue[] globals)
    {
        for (var index = 0; index < globals.Length; index++)
        {
            var metadata = program.Globals[index];
            session.SetVariable(
                metadata.Name, globals[index].Value, metadata.Type, metadata.IsExplicitlyTyped);
        }
    }
}

internal sealed record NumericInterpreterProgram(
    NumericInstruction[] Instructions,
    int TemporaryCount);

internal enum NumericOpCode : byte
{
    StoreGlobal,
    SetResult,
    Unary,
    Binary,
    Jump,
    JumpIfFalse,
    Return,
}

internal readonly record struct NumericInstruction(
    NumericOpCode Code,
    int Operand = 0,
    NumericOperand Left = default,
    NumericOperand Right = default,
    BytecodeBinaryOperator Binary = default,
    BytecodeUnaryOperator Unary = default);

internal enum NumericOperandKind : byte
{
    Constant,
    Global,
    Temporary,
}

internal readonly record struct NumericOperand(
    NumericOperandKind Kind,
    int Index,
    long Value,
    NumericValueKind ValueKind)
{
    public static NumericOperand Constant(NumericValue value) =>
        new(NumericOperandKind.Constant, 0, value.Value, value.Kind);
    public static NumericOperand Global(int index) => new(NumericOperandKind.Global, index, 0, default);
    public static NumericOperand Temporary(int index) => new(NumericOperandKind.Temporary, index, 0, default);
}

internal enum NumericValueKind : byte
{
    Integer,
    Boolean,
}

internal readonly record struct NumericValue(long Value, NumericValueKind Kind)
{
    public bool IsTrue => Value != 0;

    public object BoxedValue
    {
        get
        {
            if (Kind == NumericValueKind.Boolean) return Value != 0;
            return Value;
        }
    }

    public static NumericValue Integer(long value) => new(value, NumericValueKind.Integer);
    public static NumericValue Boolean(bool value) => new(value ? 1 : 0, NumericValueKind.Boolean);

    public static bool TryFromConstant(object? value, out NumericValue result)
    {
        switch (value)
        {
            case long integer:
                result = Integer(integer);
                return true;
            case int integer:
                result = Integer(integer);
                return true;
            case bool boolean:
                result = Boolean(boolean);
                return true;
            default:
                result = default;
                return false;
        }
    }
}
