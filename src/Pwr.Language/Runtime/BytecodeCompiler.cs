using Pwr.Language.Binding;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;

namespace Pwr.Language.Runtime;

/// <summary>Lowers the executable bound tree into compact, source-independent instructions.</summary>
internal sealed class BytecodeCompiler
{
    private readonly List<Instruction> _instructions = [];
    private readonly Dictionary<SemanticSymbol, int> _locals = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<LoopContext> _loops = [];
    private readonly Dictionary<string, int> _globalSlots;
    private readonly List<VariableOperand> _globals;
    private readonly bool _functionMode;
    private readonly SemanticSymbol? _functionSymbol;
    private readonly IReadOnlySet<SemanticSymbol> _tailCallableFunctions;
    private readonly List<BytecodeExceptionRegion> _exceptionRegions = [];
    private readonly List<BytecodeStatementRegion> _statementRegions = [];
    private readonly Stack<PredicateContext> _predicates = [];
    private int _localCount;
    private int _exceptionDepth;
    private int _finallyDepth;

    private BytecodeCompiler(
        Dictionary<string, int>? globalSlots = null,
        List<VariableOperand>? globals = null,
        bool functionMode = false,
        SemanticSymbol? functionSymbol = null,
        IReadOnlySet<SemanticSymbol>? tailCallableFunctions = null)
    {
        _globalSlots = globalSlots ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _globals = globals ?? [];
        _functionMode = functionMode;
        _functionSymbol = functionSymbol;
        _tailCallableFunctions = tailCallableFunctions ?? new HashSet<SemanticSymbol>(
            ReferenceEqualityComparer.Instance);
    }

    public static bool TryCompile(BoundProgram program, out BytecodeProgram? bytecode, out string? reason)
    {
        try
        {
            var functions = new Dictionary<string, BytecodeFunction>(StringComparer.OrdinalIgnoreCase);
            var globalSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var globals = new List<VariableOperand>();
            var declarations = program.Statements.OfType<BoundFunctionDeclaration>().ToArray();
            var tailCallableFunctions = declarations.Select(declaration => declaration.Function)
                .ToHashSet<SemanticSymbol>(ReferenceEqualityComparer.Instance);
            foreach (var declaration in declarations)
            {
                var functionCompiler = new BytecodeCompiler(
                    globalSlots,
                    globals,
                    functionMode: true,
                    functionSymbol: declaration.Function,
                    tailCallableFunctions: tailCallableFunctions);
                for (var index = 0; index < declaration.Parameters.Count; index++)
                {
                    functionCompiler._locals.Add(declaration.Parameters[index], index);
                }
                var suppliedSlots = Enumerable.Repeat(-1, declaration.Parameters.Count).ToArray();
                functionCompiler._localCount = declaration.Parameters.Count;
                for (var index = 0; index < declaration.Parameters.Count; index++)
                {
                    var metadata = declaration.ParameterMetadata[index];
                    if (metadata.DefaultValue is not null)
                    {
                        suppliedSlots[index] = functionCompiler._localCount++;
                        functionCompiler.Emit(OpCode.LoadLocal, suppliedSlots[index]);
                        var useDefault = functionCompiler.Emit(OpCode.JumpIfFalse);
                        var skipDefault = functionCompiler.Emit(OpCode.Jump);
                        functionCompiler.Patch(useDefault, functionCompiler._instructions.Count);
                        functionCompiler.CompileExpression(metadata.DefaultValue);
                        functionCompiler.Emit(OpCode.ConvertParameter, data: new ParameterConversionSite(
                            declaration.Parameters[index].Name, declaration.Parameters[index].Type));
                        functionCompiler.Emit(OpCode.StoreLocal, index);
                        functionCompiler.Patch(skipDefault, functionCompiler._instructions.Count);
                    }
                }
                functionCompiler.CompileStatement(declaration.Body);
                functionCompiler.Emit(OpCode.PushConstant, data: null);
                functionCompiler.Emit(OpCode.Return);
                functions.Add(declaration.Function.Name, new BytecodeFunction(
                    declaration.Function.Name,
                    functionCompiler._instructions.ToArray(),
                    declaration.Parameters.Select(parameter => parameter.Name).ToArray(),
                    declaration.Parameters.Select(parameter => parameter.Type).ToArray(),
                    functionCompiler._localCount,
                    declaration.Function.Type,
                    declaration.Parameters.Select(parameter => parameter.IsMandatory).ToArray(),
                    declaration.Parameters.Select(parameter => parameter.Aliases).ToArray(),
                    declaration.Parameters.Select(parameter => parameter.ParameterSets).ToArray(),
                    declaration.Function.DefaultParameterSetName,
                    declaration.Parameters.Select(parameter => parameter.ValueFromPipeline).ToArray(),
                    declaration.Parameters.Select(parameter =>
                        parameter.ValueFromPipelineByPropertyName).ToArray(),
                    declaration.Parameters.Select(parameter => parameter.Validations).ToArray(),
                    suppliedSlots,
                    functionCompiler._exceptionRegions.ToArray(),
                    functionCompiler._statementRegions.ToArray()));
            }

            var mainCompiler = new BytecodeCompiler(globalSlots, globals);
            foreach (var statement in program.Statements)
            {
                if (statement is not BoundFunctionDeclaration)
                {
                    mainCompiler.CompileStatement(statement);
                }
            }
            mainCompiler.Emit(OpCode.Return);
            var entryPoint = new BytecodeFunction(
                "<script>", mainCompiler._instructions.ToArray(), [], [], mainCompiler._localCount, TypeSymbol.Any,
                exceptionRegions: mainCompiler._exceptionRegions.ToArray(),
                statementRegions: mainCompiler._statementRegions.ToArray());
            bytecode = new BytecodeProgram(entryPoint, functions, globals.ToArray());
            reason = null;
            return true;
        }
        catch (UnsupportedBytecodeException exception)
        {
            bytecode = null;
            reason = exception.Message;
            return false;
        }
    }

    private void CompileStatement(BoundStatement statement)
    {
        var start = _instructions.Count;
        CompileStatementCore(statement);
        var end = _instructions.Count;
        if (end != start) _statementRegions.Add(new BytecodeStatementRegion(start, end));
    }

    private void CompileStatementCore(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundBlockStatement block:
                foreach (var child in block.Statements) CompileStatement(child);
                return;
            case BoundVariableDeclaration declaration:
                EnsureLocal(declaration.Variable);
                CompileExpression(declaration.Initializer);
                EmitStore(declaration.Variable, isExplicitlyTyped: true, declaration.Initializer.Type);
                return;
            case BoundAssignmentStatement assignment:
                EnsureLocal(assignment.Variable);
                if (assignment.OperatorKind != SyntaxKind.EqualsToken)
                {
                    EmitLoad(assignment.Variable);
                }
                CompileExpression(assignment.Expression);
                if (assignment.OperatorKind != SyntaxKind.EqualsToken)
                {
                    Emit(OpCode.Binary, (int)MapCompoundOperator(assignment.OperatorKind));
                }
                EmitStore(assignment.Variable, isExplicitlyTyped: false, assignment.Expression.Type);
                return;
            case BoundExpressionStatement expression:
                CompileExpression(expression.Expression);
                Emit(expression.SuppressOutput ? OpCode.Pop : OpCode.SetResult,
                    data: expression.SuppressOutput ? null : expression.Expression.Type);
                return;
            case BoundIfStatement conditional:
                CompileIf(conditional);
                return;
            case BoundWhileStatement loop:
                CompileWhile(loop, null);
                return;
            case BoundForStatement loop:
                CompileFor(loop, null);
                return;
            case BoundDoStatement loop:
                CompileDo(loop, null);
                return;
            case BoundForEachStatement loop:
                CompileForEach(loop, null);
                return;
            case BoundSwitchStatement switchStatement:
                CompileSwitch(switchStatement, null);
                return;
            case BoundTryStatement tryStatement:
                CompileTry(tryStatement);
                return;
            case BoundThrowStatement throwStatement:
                if (throwStatement.Expression is not null) CompileExpression(throwStatement.Expression);
                Emit(OpCode.Throw, throwStatement.Expression is null ? 0 : 1);
                return;
            case BoundLabeledStatement labeled:
                CompileLabeled(labeled);
                return;
            case BoundBreakStatement breakStatement:
                CurrentLoop(breakStatement.Label).BreakJumps.Add(Emit(OpCode.Leave));
                return;
            case BoundContinueStatement continueStatement:
                CurrentLoop(continueStatement.Label).ContinueJumps.Add(Emit(OpCode.Leave));
                return;
            case BoundReturnStatement returnStatement:
                if (_predicates.TryPeek(out var predicate))
                {
                    if (returnStatement.Expression is null) Emit(OpCode.PushConstant, data: null);
                    else CompileExpression(returnStatement.Expression);
                    Emit(OpCode.CapturePredicateReturn);
                    predicate.ReturnJumps.Add(Emit(OpCode.Leave));
                    return;
                }
                if (returnStatement.Expression is BoundCallExpression call && GetTailCallKind(call) is { } tailCall)
                {
                    CompileCall(call, tailCall: tailCall);
                    return;
                }
                if (returnStatement.Expression is null) Emit(OpCode.PushConstant, data: null);
                else CompileExpression(returnStatement.Expression);
                Emit(OpCode.Return);
                return;
            case BoundParameterBlockStatement:
            case BoundAttributeStatement:
            case BoundUsingStatement:
            case BoundFunctionDeclaration:
                return;
            default:
                throw Unsupported(statement, statement.Kind.ToString());
        }
    }

    private void CompileTry(BoundTryStatement statement)
    {
        var tryStart = _instructions.Count;
        _exceptionDepth++;
        CompileStatement(statement.Body);
        _exceptionDepth--;
        var leaves = new List<int> { Emit(OpCode.Leave) };
        var tryEnd = _instructions.Count;
        var catches = new List<BytecodeCatchClause>();
        foreach (var clause in statement.Catches)
        {
            var errorSlot = _localCount++;
            _locals.Add(clause.CurrentError, errorSlot);
            var start = _instructions.Count;
            _exceptionDepth++;
            CompileStatement(clause.Body);
            _exceptionDepth--;
            leaves.Add(Emit(OpCode.Leave));
            var end = _instructions.Count;
            catches.Add(new BytecodeCatchClause(
                clause.Types.Select(type => type.ClrType).ToArray(), errorSlot, start, end));
        }

        int? finallyStart = null;
        int? finallyEnd = null;
        if (statement.FinallyBody is not null)
        {
            finallyStart = _instructions.Count;
            _finallyDepth++;
            CompileStatement(statement.FinallyBody);
            _finallyDepth--;
            Emit(OpCode.EndFinally);
            finallyEnd = _instructions.Count;
        }
        var regionEnd = _instructions.Count;
        foreach (var leave in leaves) Patch(leave, regionEnd);
        _exceptionRegions.Add(new BytecodeExceptionRegion(
            tryStart, tryEnd, catches, finallyStart, finallyEnd));
    }

    private void CompileIf(BoundIfStatement statement)
    {
        var endJumps = new List<int>();
        foreach (var clause in statement.Clauses)
        {
            CompileExpression(clause.Condition);
            var nextClause = Emit(OpCode.JumpIfFalse);
            CompileStatement(clause.Body);
            endJumps.Add(Emit(OpCode.Jump));
            Patch(nextClause, _instructions.Count);
        }
        if (statement.ElseBody is not null) CompileStatement(statement.ElseBody);
        foreach (var jump in endJumps) Patch(jump, _instructions.Count);
    }

    private void CompileWhile(BoundWhileStatement statement, string? label)
    {
        var condition = _instructions.Count;
        CompileExpression(statement.Condition);
        var exit = Emit(OpCode.JumpIfFalse);
        var context = PushLoop(label);
        CompileStatement(statement.Body);
        PatchContinues(context, condition);
        Emit(OpCode.Jump, condition);
        var end = _instructions.Count;
        Patch(exit, end);
        PopLoop(context, end);
    }

    private void CompileFor(BoundForStatement statement, string? label)
    {
        if (statement.Initializer is not null)
        {
            CompileExpression(statement.Initializer);
            Emit(OpCode.Pop);
        }
        var condition = _instructions.Count;
        var exit = -1;
        if (statement.Condition is not null)
        {
            CompileExpression(statement.Condition);
            exit = Emit(OpCode.JumpIfFalse);
        }
        var context = PushLoop(label);
        CompileStatement(statement.Body);
        var iterator = _instructions.Count;
        PatchContinues(context, iterator);
        if (statement.Iterator is not null)
        {
            CompileExpression(statement.Iterator);
            Emit(OpCode.Pop);
        }
        Emit(OpCode.Jump, condition);
        var end = _instructions.Count;
        if (exit >= 0) Patch(exit, end);
        PopLoop(context, end);
    }

    private void CompileDo(BoundDoStatement statement, string? label)
    {
        var body = _instructions.Count;
        var context = PushLoop(label);
        CompileStatement(statement.Body);
        var condition = _instructions.Count;
        PatchContinues(context, condition);
        CompileExpression(statement.Condition);
        if (statement.IsUntil)
        {
            Emit(OpCode.JumpIfFalse, body);
        }
        else
        {
            var end = Emit(OpCode.JumpIfFalse);
            Emit(OpCode.Jump, body);
            Patch(end, _instructions.Count);
        }
        PopLoop(context, _instructions.Count);
    }

    private void CompileForEach(BoundForEachStatement statement, string? label)
    {
        EnsureLocal(statement.Variable);
        var enumeratorSlot = _localCount++;
        CompileExpression(statement.Collection);
        Emit(OpCode.GetEnumerator);
        Emit(OpCode.StoreLocal, enumeratorSlot);
        var moveNext = _instructions.Count;
        Emit(OpCode.CheckCancellation);
        Emit(OpCode.LoadLocal, enumeratorSlot);
        Emit(OpCode.EnumeratorMoveNext);
        var exit = Emit(OpCode.JumpIfFalse);
        Emit(OpCode.LoadLocal, enumeratorSlot);
        Emit(OpCode.EnumeratorCurrent);
        EmitStore(statement.Variable, isExplicitlyTyped: false, statement.Variable.Type);
        var context = PushLoop(label);
        CompileStatement(statement.Body);
        PatchContinues(context, moveNext);
        Emit(OpCode.Jump, moveNext);
        var end = _instructions.Count;
        Patch(exit, end);
        PopLoop(context, end);
    }

    private void CompileSwitch(BoundSwitchStatement statement, string? label)
    {
        if (!SwitchMatcher.TryGetOptions(statement.Parameters, out var options, out var unsupportedParameter))
        {
            throw Unsupported(statement, $"switch parameter '{unsupportedParameter}'");
        }
        var currentItemSlot = _localCount++;
        _locals.Add(statement.CurrentItem, currentItemSlot);
        var enumeratorSlot = _localCount++;
        var matchedSlot = _localCount++;
        CompileExpression(statement.Condition);
        Emit(OpCode.GetSwitchEnumerator);
        Emit(OpCode.StoreLocal, enumeratorSlot);

        var moveNext = _instructions.Count;
        Emit(OpCode.CheckCancellation);
        Emit(OpCode.LoadLocal, enumeratorSlot);
        Emit(OpCode.EnumeratorMoveNext);
        var exit = Emit(OpCode.JumpIfFalse);
        Emit(OpCode.LoadLocal, enumeratorSlot);
        Emit(OpCode.EnumeratorCurrent);
        Emit(OpCode.StoreLocal, currentItemSlot);
        Emit(OpCode.PushConstant, data: false);
        Emit(OpCode.StoreLocal, matchedSlot);

        var context = PushLoop(label);
        foreach (var clause in statement.Clauses)
        {
            if (clause.Label is BoundScriptBlockExpression predicate)
            {
                CompilePredicate(predicate);
            }
            else
            {
                Emit(OpCode.LoadLocal, currentItemSlot);
                CompileExpression(clause.Label!);
                Emit(OpCode.SwitchMatch, data: options);
            }
            var nextClause = Emit(OpCode.JumpIfFalse);
            Emit(OpCode.PushConstant, data: true);
            Emit(OpCode.StoreLocal, matchedSlot);
            CompileStatement(clause.Body);
            Patch(nextClause, _instructions.Count);
        }
        if (statement.DefaultBody is not null)
        {
            Emit(OpCode.LoadLocal, matchedSlot);
            var useDefault = Emit(OpCode.JumpIfFalse);
            var skipDefault = Emit(OpCode.Jump);
            Patch(useDefault, _instructions.Count);
            CompileStatement(statement.DefaultBody);
            Patch(skipDefault, _instructions.Count);
        }

        var nextInput = _instructions.Count;
        PatchContinues(context, nextInput);
        Emit(OpCode.Jump, moveNext);
        var dispose = _instructions.Count;
        Patch(exit, dispose);
        PopLoop(context, dispose);
        Emit(OpCode.LoadLocal, enumeratorSlot);
        Emit(OpCode.DisposeEnumerator);
    }

    private void CompilePredicate(BoundScriptBlockExpression predicate)
    {
        var slots = BoundVariableWrites.Collect(predicate.Body)
            .Select(GetPredicateVariableSlot)
            .Distinct()
            .ToArray();
        var begin = Emit(OpCode.BeginPredicate, data: slots);
        var context = new PredicateContext();
        _predicates.Push(context);
        try
        {
            CompileStatement(predicate.Body);
        }
        finally
        {
            _ = _predicates.Pop();
        }
        var end = Emit(OpCode.EndPredicate);
        foreach (var leave in context.ReturnJumps) Patch(leave, end);
        Patch(begin, end + 1);
    }

    private PredicateVariableSlot GetPredicateVariableSlot(SemanticSymbol variable)
    {
        EnsureLocal(variable);
        return _locals.TryGetValue(variable, out var localSlot)
            ? new PredicateVariableSlot(IsLocal: true, localSlot)
            : new PredicateVariableSlot(
                IsLocal: false,
                GetGlobalSlot(variable, isExplicitlyTyped: false));
    }

    private void CompileLabeled(BoundLabeledStatement statement)
    {
        switch (statement.Statement)
        {
            case BoundWhileStatement loop: CompileWhile(loop, statement.Label); break;
            case BoundForStatement loop: CompileFor(loop, statement.Label); break;
            case BoundDoStatement loop: CompileDo(loop, statement.Label); break;
            case BoundForEachStatement loop: CompileForEach(loop, statement.Label); break;
            case BoundSwitchStatement switchStatement: CompileSwitch(switchStatement, statement.Label); break;
            default: throw Unsupported(statement, "labels on non-loop statements");
        }
    }

    private void CompileExpression(BoundExpression expression)
    {
        switch (expression)
        {
            case BoundLiteralExpression literal:
                Emit(OpCode.PushConstant, data: literal.Value);
                return;
            case BoundVariableExpression variable:
                EmitLoad(variable.Variable);
                return;
            case BoundUnaryExpression unary when unary.OperatorKind is SyntaxKind.PlusToken or SyntaxKind.MinusToken:
                CompileExpression(unary.Operand);
                Emit(OpCode.Unary, (int)(unary.OperatorKind == SyntaxKind.PlusToken
                    ? BytecodeUnaryOperator.Identity : BytecodeUnaryOperator.Negate));
                return;
            case BoundUnaryExpression unary when unary.OperatorKind is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken:
                CompilePrefixMutation(unary);
                return;
            case BoundBinaryExpression binary:
                CompileExpression(binary.Left);
                CompileExpression(binary.Right);
                Emit(OpCode.Binary, (int)MapBinaryOperator(binary.OperatorKind));
                return;
            case BoundCallExpression call:
                CompileCall(call);
                return;
            case BoundPipelineExpression pipeline:
                CompilePipeline(pipeline);
                return;
            case BoundArrayExpression array:
                foreach (var element in array.Elements) CompileExpression(element);
                Emit(OpCode.BuildArray, array.Elements.Count);
                return;
            case BoundHashtableExpression hashtable:
                foreach (var entry in hashtable.Entries) CompileExpression(entry.Value);
                Emit(OpCode.BuildHashtable, hashtable.Entries.Count,
                    hashtable.Entries.Select(entry => entry.Key).ToArray());
                return;
            case BoundAssignmentExpression assignment when assignment.Target is BoundVariableExpression variable:
                CompileVariableAssignment(variable.Variable, assignment.OperatorKind, assignment.Expression);
                return;
            case BoundPostfixUnaryExpression postfix when postfix.Operand is BoundVariableExpression variable:
                EnsureLocal(variable.Variable);
                EmitLoad(variable.Variable);
                Emit(OpCode.Duplicate);
                Emit(OpCode.PushConstant, data: 1L);
                Emit(OpCode.Binary, (int)(postfix.OperatorKind == SyntaxKind.PlusPlusToken
                    ? BytecodeBinaryOperator.Add : BytecodeBinaryOperator.Subtract));
                EmitStore(variable.Variable, isExplicitlyTyped: false, variable.Type);
                return;
            case BoundTypeExpression type:
                Emit(OpCode.PushConstant, data: type.Type.ClrType);
                return;
            case BoundCastExpression cast:
                CompileExpression(cast.Expression);
                Emit(OpCode.Convert, data: cast.Type.ClrType);
                return;
            case BoundIndexExpression index:
                CompileExpression(index.Receiver);
                CompileExpression(index.Index);
                Emit(OpCode.GetIndex);
                return;
            case BoundMemberAccessExpression member:
                CompileExpression(member.Receiver);
                Emit(OpCode.GetMember, data: member.Name);
                return;
            case BoundStaticMemberAccessExpression member:
                CompileExpression(member.Receiver);
                Emit(OpCode.GetStaticMember, data: member.Name);
                return;
            case BoundInvocationExpression invocation:
                CompileInvocation(invocation);
                return;
            default:
                throw Unsupported(expression, expression.Kind.ToString());
        }
    }

    private OpCode? GetTailCallKind(BoundCallExpression call)
    {
        if (_exceptionDepth != 0 || _finallyDepth != 0 ||
            _functionSymbol is null || call.Function?.Kind != SemanticSymbolKind.Function) return null;
        return _tailCallableFunctions.Contains(call.Function) ? OpCode.TailCall : OpCode.TailCallSession;
    }

    private void CompileCall(
        BoundCallExpression call,
        bool preserveStream = false,
        OpCode? tailCall = null)
    {
        var arguments = call.ParameterArguments.Count == 0
            ? call.Arguments
            : call.ParameterArguments.Select(argument => argument.Value).ToArray();
        foreach (var argument in arguments) CompileExpression(argument);
        var names = call.ParameterArguments.Count == 0
            ? Enumerable.Repeat<string?>(null, arguments.Count).ToArray()
            : call.ParameterArguments.Select(argument =>
                argument.SuppliedName ?? argument.Parameter.Name).ToArray();
        Emit(tailCall ?? (preserveStream ? OpCode.CallStream : OpCode.Call),
            data: new CallSite(call.Name, arguments.Count, names));
    }

    private void CompilePipeline(BoundPipelineExpression pipeline)
    {
        if (pipeline.Elements.Count == 0)
        {
            Emit(OpCode.PushConstant, data: null);
            return;
        }

        if (pipeline.Elements[0] is BoundCallExpression firstCall)
        {
            CompileCall(firstCall, preserveStream: true);
        }
        else
        {
            CompileExpression(pipeline.Elements[0]);
        }
        for (var index = 1; index < pipeline.Elements.Count; index++)
        {
            if (pipeline.Elements[index] is not BoundCallExpression call)
            {
                throw Unsupported(pipeline, "a pipeline stage that is not a command call");
            }
            var arguments = call.ParameterArguments.Count == 0
                ? call.Arguments
                : call.ParameterArguments.Select(argument => argument.Value).ToArray();
            foreach (var argument in arguments) CompileExpression(argument);
            var names = call.ParameterArguments.Count == 0
                ? Enumerable.Repeat<string?>(null, arguments.Count).ToArray()
                : call.ParameterArguments.Select(argument =>
                    argument.SuppliedName ?? argument.Parameter.Name).ToArray();
            Emit(OpCode.PipeCall, data: new CallSite(call.Name, arguments.Count, names));
        }
    }

    private void CompileInvocation(BoundInvocationExpression invocation)
    {
        switch (invocation.Target)
        {
            case BoundMemberAccessExpression member:
                CompileExpression(member.Receiver);
                foreach (var argument in invocation.Arguments) CompileExpression(argument);
                Emit(OpCode.InvokeMember, data: new MemberCallSite(member.Name, invocation.Arguments.Count, false));
                return;
            case BoundStaticMemberAccessExpression member:
                CompileExpression(member.Receiver);
                foreach (var argument in invocation.Arguments) CompileExpression(argument);
                Emit(OpCode.InvokeMember, data: new MemberCallSite(member.Name, invocation.Arguments.Count, true));
                return;
            default:
                CompileExpression(invocation.Target);
                foreach (var argument in invocation.Arguments) CompileExpression(argument);
                Emit(OpCode.InvokeDelegate, invocation.Arguments.Count);
                return;
        }
    }

    private void CompilePrefixMutation(BoundUnaryExpression unary)
    {
        if (unary.Operand is not BoundVariableExpression variable)
        {
            throw Unsupported(unary, "prefix mutation of a non-variable target");
        }
        EnsureLocal(variable.Variable);
        EmitLoad(variable.Variable);
        Emit(OpCode.PushConstant, data: 1L);
        Emit(OpCode.Binary, (int)(unary.OperatorKind == SyntaxKind.PlusPlusToken
            ? BytecodeBinaryOperator.Add : BytecodeBinaryOperator.Subtract));
        Emit(OpCode.Duplicate);
        EmitStore(variable.Variable, isExplicitlyTyped: false, variable.Type);
    }

    private void CompileVariableAssignment(
        SemanticSymbol variable, SyntaxKind operatorKind, BoundExpression expression)
    {
        EnsureLocal(variable);
        if (operatorKind != SyntaxKind.EqualsToken) EmitLoad(variable);
        CompileExpression(expression);
        if (operatorKind != SyntaxKind.EqualsToken)
        {
            Emit(OpCode.Binary, (int)MapCompoundOperator(operatorKind));
        }
        Emit(OpCode.Duplicate);
        EmitStore(variable, isExplicitlyTyped: false, expression.Type);
    }

    private void EmitLoad(SemanticSymbol variable)
    {
        if (_locals.TryGetValue(variable, out var slot)) Emit(OpCode.LoadLocal, slot);
        else Emit(OpCode.LoadGlobal, GetGlobalSlot(variable, isExplicitlyTyped: false));
    }

    private void EnsureLocal(SemanticSymbol variable)
    {
        if (_functionMode && !IsExplicitNonLocal(variable.Name) && !_locals.ContainsKey(variable))
            _locals.Add(variable, _localCount++);
    }

    private static bool IsExplicitNonLocal(string name) =>
        name.StartsWith("$global:", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("$script:", StringComparison.OrdinalIgnoreCase);

    private void EmitStore(SemanticSymbol variable, bool isExplicitlyTyped, Semantics.TypeSymbol storedType)
    {
        if (_locals.TryGetValue(variable, out var slot))
        {
            Emit(OpCode.StoreLocal, slot);
            return;
        }
        Emit(OpCode.StoreGlobal, GetGlobalSlot(variable, isExplicitlyTyped, storedType));
    }

    private int GetGlobalSlot(
        SemanticSymbol variable,
        bool isExplicitlyTyped,
        Semantics.TypeSymbol? storedType = null)
    {
        var name = NormalizeExplicitScope(variable.Name);
        var type = variable.Type == Semantics.TypeSymbol.Any && storedType is not null
            ? storedType
            : variable.Type;
        if (_globalSlots.TryGetValue(name, out var slot))
        {
            var existing = _globals[slot];
            if (isExplicitlyTyped && !existing.IsExplicitlyTyped ||
                existing.Type == Semantics.TypeSymbol.Any && type != Semantics.TypeSymbol.Any)
            {
                _globals[slot] = new VariableOperand(
                    variable.Name,
                    type,
                    existing.IsExplicitlyTyped || isExplicitlyTyped);
            }
            return slot;
        }
        slot = _globals.Count;
        _globalSlots.Add(name, slot);
        _globals.Add(new VariableOperand(name, type, isExplicitlyTyped));
        return slot;
    }

    private static string NormalizeExplicitScope(string name)
    {
        var separator = name.IndexOf(':');
        if (separator <= 0) return name;
        var prefix = name[..separator].TrimStart('$');
        return prefix.Equals("global", StringComparison.OrdinalIgnoreCase) ||
            prefix.Equals("script", StringComparison.OrdinalIgnoreCase)
            ? "$" + name[(separator + 1)..].TrimStart('$')
            : name;
    }

    private LoopContext PushLoop(string? label)
    {
        var context = new LoopContext(label);
        _loops.Push(context);
        return context;
    }

    private void PatchContinues(LoopContext context, int target)
    {
        foreach (var jump in context.ContinueJumps) Patch(jump, target);
        context.ContinueJumps.Clear();
    }

    private void PopLoop(LoopContext context, int breakTarget)
    {
        if (!ReferenceEquals(_loops.Pop(), context)) throw new InvalidOperationException("Loop stack is corrupt.");
        foreach (var jump in context.BreakJumps) Patch(jump, breakTarget);
    }

    private LoopContext CurrentLoop(string? label)
    {
        var context = label is null
            ? _loops.TryPeek(out var current) ? current : null
            : _loops.FirstOrDefault(loop => string.Equals(loop.Label, label, StringComparison.OrdinalIgnoreCase));
        return context ?? throw new UnsupportedBytecodeException($"Loop target '{label ?? "<nearest>"}' is unavailable.");
    }

    private int Emit(OpCode code, int operand = 0, object? data = null)
    {
        _instructions.Add(new Instruction(code, operand, data));
        return _instructions.Count - 1;
    }

    private void Patch(int instruction, int target) =>
        _instructions[instruction] = _instructions[instruction] with { Operand = target };

    private static BytecodeBinaryOperator MapCompoundOperator(SyntaxKind kind) => kind switch
    {
        SyntaxKind.PlusEqualsToken => BytecodeBinaryOperator.Add,
        SyntaxKind.MinusEqualsToken => BytecodeBinaryOperator.Subtract,
        SyntaxKind.StarEqualsToken => BytecodeBinaryOperator.Multiply,
        SyntaxKind.SlashEqualsToken => BytecodeBinaryOperator.Divide,
        _ => throw new UnsupportedBytecodeException($"Compound operator '{kind}' is not supported by bytecode."),
    };

    private static BytecodeBinaryOperator MapBinaryOperator(SyntaxKind kind) => kind switch
    {
        SyntaxKind.PlusToken => BytecodeBinaryOperator.Add,
        SyntaxKind.MinusToken => BytecodeBinaryOperator.Subtract,
        SyntaxKind.StarToken => BytecodeBinaryOperator.Multiply,
        SyntaxKind.SlashToken => BytecodeBinaryOperator.Divide,
        SyntaxKind.EqualsEqualsToken => BytecodeBinaryOperator.Equal,
        SyntaxKind.NotEqualsToken => BytecodeBinaryOperator.NotEqual,
        SyntaxKind.AndToken => BytecodeBinaryOperator.And,
        SyntaxKind.OrToken => BytecodeBinaryOperator.Or,
        SyntaxKind.LessToken => BytecodeBinaryOperator.Less,
        SyntaxKind.LessOrEqualsToken => BytecodeBinaryOperator.LessOrEqual,
        SyntaxKind.GreaterToken => BytecodeBinaryOperator.Greater,
        SyntaxKind.GreaterOrEqualsToken => BytecodeBinaryOperator.GreaterOrEqual,
        SyntaxKind.MatchToken => BytecodeBinaryOperator.Match,
        SyntaxKind.RangeToken => BytecodeBinaryOperator.Range,
        _ => throw new UnsupportedBytecodeException($"Binary operator '{kind}' is not supported by bytecode."),
    };

    private static UnsupportedBytecodeException Unsupported(BoundNode node, string feature) =>
        new($"Bound node '{node.Kind}' requires the tree interpreter ({feature}).");

    private sealed class LoopContext(string? label)
    {
        public string? Label { get; } = label;
        public List<int> BreakJumps { get; } = [];
        public List<int> ContinueJumps { get; } = [];
    }

    private sealed class PredicateContext
    {
        public List<int> ReturnJumps { get; } = [];
    }

    private sealed class UnsupportedBytecodeException(string message) : Exception(message);
}
