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

/// <summary>Selects how an already-compiled bytecode program is executed.</summary>
public enum BytecodeExecutionMode
{
    /// <summary>Uses the CLR JIT tier when supported and the portable VM otherwise.</summary>
    Automatic,

    /// <summary>Always executes the lowered instructions with the portable bytecode VM.</summary>
    VirtualMachine,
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
    ConvertParameter,
    BuildArray,
    BuildHashtable,
    GetIndex,
    GetMember,
    GetStaticMember,
    InvokeMember,
    InvokeDelegate,
    GetEnumerator,
    GetSwitchEnumerator,
    EnumeratorMoveNext,
    EnumeratorCurrent,
    DisposeEnumerator,
    SwitchMatch,
    BeginPredicate,
    EndPredicate,
    CapturePredicateReturn,
    CheckCancellation,
    Jump,
    Leave,
    JumpIfFalse,
    Throw,
    EndFinally,
    Call,
    TailCall,
    TailCallSession,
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

internal sealed record ParameterConversionSite(string Name, TypeSymbol Type);

internal readonly record struct PredicateVariableSlot(bool IsLocal, int Slot);

internal sealed record BytecodeCatchClause(IReadOnlyList<Type> Types, int ErrorSlot, int Start, int End);

internal sealed record BytecodeStatementRegion(int Start, int End);

internal sealed record BytecodeExceptionRegion(
    int TryStart,
    int TryEnd,
    IReadOnlyList<BytecodeCatchClause> Catches,
    int? FinallyStart,
    int? FinallyEnd)
{
    public bool Contains(int instruction) =>
        instruction >= TryStart && instruction < TryEnd ||
        Catches.Any(clause => instruction >= clause.Start && instruction < clause.End) ||
        FinallyStart is { } start && FinallyEnd is { } end && instruction >= start && instruction < end;

    public bool IsInTry(int instruction) => instruction >= TryStart && instruction < TryEnd;

    public bool IsInFinally(int instruction) =>
        FinallyStart is { } start && FinallyEnd is { } end && instruction >= start && instruction < end;

    public int End => Math.Max(
        TryEnd,
        Math.Max(Catches.Count == 0 ? TryEnd : Catches.Max(clause => clause.End), FinallyEnd ?? TryEnd));
}

internal sealed class BytecodeFunction(
    string name,
    Instruction[] instructions,
    IReadOnlyList<string> parameterNames,
    IReadOnlyList<TypeSymbol> parameterTypes,
    int localCount,
    TypeSymbol returnType,
    IReadOnlyList<bool>? mandatoryParameters = null,
    IReadOnlyList<IReadOnlyList<string>>? parameterAliases = null,
    IReadOnlyList<IReadOnlyList<ParameterSetMetadata>>? parameterSets = null,
    string? defaultParameterSetName = null,
    IReadOnlyList<bool>? valueFromPipelineParameters = null,
    IReadOnlyList<bool>? valueFromPipelineByPropertyNameParameters = null,
    IReadOnlyList<IReadOnlyList<ParameterValidationMetadata>>? parameterValidations = null,
    IReadOnlyList<int>? parameterSuppliedSlots = null,
    IReadOnlyList<BytecodeExceptionRegion>? exceptionRegions = null,
    IReadOnlyList<BytecodeStatementRegion>? statementRegions = null)
{
    public string Name { get; } = name;
    public Instruction[] Instructions { get; } = instructions;
    public IReadOnlyList<string> ParameterNames { get; } = parameterNames;
    public IReadOnlyList<TypeSymbol> ParameterTypes { get; } = parameterTypes;
    public IReadOnlyList<bool> MandatoryParameters { get; } = mandatoryParameters ??
        Enumerable.Repeat(false, parameterNames.Count).ToArray();
    public IReadOnlyList<IReadOnlyList<string>> ParameterAliases { get; } = parameterAliases ??
        Enumerable.Repeat<IReadOnlyList<string>>([], parameterNames.Count).ToArray();
    public IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> ParameterSets { get; } = parameterSets ??
        Enumerable.Repeat<IReadOnlyList<ParameterSetMetadata>>([], parameterNames.Count).ToArray();
    public IReadOnlyList<string> ParameterSetNames { get; } = ParameterSetResolver.GetSetNames(
        parameterSets ?? Enumerable.Repeat<IReadOnlyList<ParameterSetMetadata>>([], parameterNames.Count).ToArray(),
        defaultParameterSetName);
    public string? DefaultParameterSetName { get; } = defaultParameterSetName;
    public IReadOnlyList<bool> ValueFromPipelineParameters { get; } = valueFromPipelineParameters ??
        Enumerable.Repeat(false, parameterNames.Count).ToArray();
    public IReadOnlyList<bool> ValueFromPipelineByPropertyNameParameters { get; } =
        valueFromPipelineByPropertyNameParameters ?? Enumerable.Repeat(false, parameterNames.Count).ToArray();
    public IReadOnlyList<IReadOnlyList<ParameterValidationMetadata>> ParameterValidations { get; } =
        parameterValidations ?? Enumerable.Repeat<IReadOnlyList<ParameterValidationMetadata>>(
            [], parameterNames.Count).ToArray();
    public IReadOnlyList<int> ParameterSuppliedSlots { get; } = parameterSuppliedSlots ??
        Enumerable.Repeat(-1, parameterNames.Count).ToArray();
    public IReadOnlyList<BytecodeExceptionRegion> ExceptionRegions { get; } = exceptionRegions ?? [];
    public IReadOnlyList<BytecodeStatementRegion> StatementRegions { get; } = statementRegions ?? [];
    public IReadOnlyList<RuntimeParameterMetadata> RuntimeParameters { get; } = parameterNames.Select((name, index) =>
        new RuntimeParameterMetadata(
            name,
            parameterTypes[index],
            index,
            mandatoryParameters?[index] ?? false,
            parameterAliases?[index] ?? [],
            parameterSets?[index] ?? [],
            valueFromPipelineParameters?[index] ?? false,
            valueFromPipelineByPropertyNameParameters?[index] ?? false,
            parameterValidations?[index] ?? [])).ToArray();
    private RuntimeParameterBindingTable? _bindingTable;
    public RuntimeParameterBindingTable BindingTable =>
        _bindingTable ??= new RuntimeParameterBindingTable(RuntimeParameters, DefaultParameterSetName);
    public bool AcceptsPipelineInput => BindingTable.AcceptsPipelineInput;
    public int LocalCount { get; } = localCount;
    public TypeSymbol ReturnType { get; } = returnType;
}

internal sealed record BytecodeProgram(
    BytecodeFunction EntryPoint,
    IReadOnlyDictionary<string, BytecodeFunction> Functions,
    IReadOnlyList<VariableOperand> Globals);
