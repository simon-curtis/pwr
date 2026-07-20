using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>The execution engine used for a successful evaluation.</summary>
public enum ExecutionEngine
{
    None,
    Bytecode,
    TieredJit,
    TreeInterpreter,
}

internal enum OpCode : byte
{
    PushConstant,
    LoadGlobal,
    StoreGlobal,
    LoadLocal,
    StoreLocal,
    Duplicate,
    Pop,
    SetResult,
    Unary,
    Binary,
    Convert,
    BuildArray,
    BuildHashtable,
    GetIndex,
    GetMember,
    GetStaticMember,
    InvokeMember,
    InvokeDelegate,
    GetEnumerator,
    EnumeratorMoveNext,
    EnumeratorCurrent,
    Jump,
    JumpIfFalse,
    Call,
    CallStream,
    PipeCall,
    Return,
}

internal enum BytecodeUnaryOperator : byte
{
    Identity,
    Negate,
}

internal enum BytecodeBinaryOperator : byte
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Equal,
    NotEqual,
    And,
    Or,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    Match,
    Range,
}

internal readonly record struct Instruction(OpCode Code, int Operand = 0, object? Data = null);

internal sealed record VariableOperand(string Name, TypeSymbol Type, bool IsExplicitlyTyped);

internal sealed record CallSite(string Name, int ArgumentCount, IReadOnlyList<string?> ParameterNames);

internal sealed record MemberCallSite(string Name, int ArgumentCount, bool IsStatic);

internal sealed class BytecodeFunction(
    string name,
    IReadOnlyList<Instruction> instructions,
    IReadOnlyList<string> parameterNames,
    IReadOnlyList<TypeSymbol> parameterTypes,
    int localCount,
    TypeSymbol returnType)
{
    public string Name { get; } = name;
    public IReadOnlyList<Instruction> Instructions { get; } = instructions;
    public IReadOnlyList<string> ParameterNames { get; } = parameterNames;
    public IReadOnlyList<TypeSymbol> ParameterTypes { get; } = parameterTypes;
    public int LocalCount { get; } = localCount;
    public TypeSymbol ReturnType { get; } = returnType;
}

internal sealed record BytecodeProgram(
    BytecodeFunction EntryPoint,
    IReadOnlyDictionary<string, BytecodeFunction> Functions,
    IReadOnlyList<VariableOperand> Globals);
