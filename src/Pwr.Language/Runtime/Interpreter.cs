using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Pwr.Language.Binding;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;

namespace Pwr.Language.Runtime;

internal sealed class Interpreter(BoundProgram program, EvaluationSession session)
{
    private readonly Stack<ScriptThrowException> _caughtExceptions = [];
    private readonly Stack<List<object?>> _outputCaptures = [];
    private int _protectedDepth;
    private readonly Dictionary<string, BoundFunctionDeclaration> _functions =
        program.Statements.OfType<BoundFunctionDeclaration>().ToDictionary(
            function => function.Function.Name,
            StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RuntimeParameterBindingTable> _runtimeParameters =
        program.Statements.OfType<BoundFunctionDeclaration>().ToDictionary(
            function => function.Function.Name,
            function => new RuntimeParameterBindingTable(
                function.Parameters.Select((parameter, index) => new RuntimeParameterMetadata(
                        parameter.Name,
                        parameter.Type,
                        index,
                        parameter.IsMandatory,
                        parameter.Aliases,
                        parameter.ParameterSets,
                        parameter.ValueFromPipeline,
                        parameter.ValueFromPipelineByPropertyName,
                        parameter.Validations))
                    .ToArray(),
                function.Function.DefaultParameterSetName),
            StringComparer.OrdinalIgnoreCase);

    public object? Evaluate()
    {
        if (_functions.Count != 0 && BytecodeCompiler.TryCompile(
            new BoundProgram(_functions.Values.Cast<BoundStatement>().ToArray(), []),
            out var functionProgram,
            out _))
        {
            session.RegisterFunctions(functionProgram!);
        }
        try
        {
            return EvaluateStatements(program.Statements);
        }
        catch (ReturnSignal signal)
        {
            return signal.Value;
        }
        catch (ExitSignal signal)
        {
            return signal.Value;
        }
        catch (ScriptThrowException exception)
        {
            session.RecordError(exception, writeOutput: true);
            return null;
        }
        catch (Exception exception) when (IsRuntimeFailure(exception))
        {
            session.RecordError(ScriptThrowException.FromRuntime(exception), writeOutput: true);
            return null;
        }
    }

    private object? EvaluateStatement(BoundStatement statement)
    {
        switch (statement)
        {
            case BoundErrorStatement:
                return null;
            case BoundBlockStatement block:
                return EvaluateStatements(block.Statements);
            case BoundVariableDeclaration declaration:
                var initialValue = EvaluateExpression(declaration.Initializer);
                session.SetVariableState(declaration.Variable.Name, new(
                    declaration.Variable.Type,
                    true,
                    initialValue));
                return null;
            case BoundAssignmentStatement assignment:
                var assignedValue = EvaluateExpression(assignment.Expression);
                if (assignment.OperatorKind != SyntaxKind.EqualsToken)
                {
                    var existingValue = session.GetVariableState(assignment.Variable.Name)?.Value;
                    assignedValue = ApplyBinary(existingValue, assignment.OperatorKind switch
                    {
                        SyntaxKind.PlusEqualsToken => SyntaxKind.PlusToken,
                        SyntaxKind.MinusEqualsToken => SyntaxKind.MinusToken,
                        SyntaxKind.StarEqualsToken => SyntaxKind.StarToken,
                        SyntaxKind.SlashEqualsToken => SyntaxKind.SlashToken,
                        _ => throw new InvalidOperationException(
                            $"Unexpected assignment operator {assignment.OperatorKind}."),
                    }, assignedValue);
                }
                session.SetVariableState(assignment.Variable.Name, new(
                    assignment.Variable.Type,
                    session.GetVariableState(assignment.Variable.Name)?.IsExplicitlyTyped == true,
                    assignedValue));
                return null;
            case BoundExpressionStatement expression:
                var expressionValue = EvaluateExpression(expression.Expression);
                return expression.SuppressOutput ? null : expressionValue;
            case BoundIfStatement conditional:
                foreach (var clause in conditional.Clauses)
                {
                    if (IsTrue(EvaluateExpression(clause.Condition)))
                    {
                        return EvaluateStatement(clause.Body);
                    }
                }
                return conditional.ElseBody is null ? null : EvaluateStatement(conditional.ElseBody);
            case BoundWhileStatement loop:
                return EvaluateWhile(loop, null);
            case BoundForEachStatement loop:
                return EvaluateForEach(loop, null);
            case BoundForStatement loop:
                return EvaluateFor(loop, null);
            case BoundDoStatement loop:
                return EvaluateDo(loop, null);
            case BoundSwitchStatement switchStatement:
                return EvaluateSwitch(switchStatement, null);
            case BoundTryStatement tryStatement:
                return EvaluateTry(tryStatement);
            case BoundThrowStatement throwStatement:
                throw throwStatement.Expression is null && _caughtExceptions.TryPeek(out var caught)
                    ? caught
                    : new ScriptThrowException(throwStatement.Expression is null
                        ? null : EvaluateExpression(throwStatement.Expression));
            case BoundExitStatement exitStatement:
                throw new ExitSignal(exitStatement.Expression is null
                    ? 0L : EvaluateExpression(exitStatement.Expression));
            case BoundAttributeStatement attribute:
                foreach (var argument in attribute.Arguments) _ = EvaluateExpression(argument);
                return null;
            case BoundParameterBlockStatement parameterBlock:
                for (var index = 0; index < parameterBlock.Parameters.Count; index++)
                {
                    var parameter = parameterBlock.Parameters[index];
                    var metadata = index < parameterBlock.ParameterMetadata.Count
                        ? parameterBlock.ParameterMetadata[index]
                        : null;
                    var defaultValue = metadata?.DefaultValue is null
                        ? null
                        : EvaluateExpression(metadata.DefaultValue);
                    if (session.GetLocalVariableState(parameter.Name) is null)
                        session.SetVariableState(parameter.Name, new(
                            parameter.Type, parameter.Type != TypeSymbol.Any, defaultValue));
                }
                return null;
            case BoundUsingStatement:
                return null;
            case BoundNamedBlockStatement namedBlock:
                return EvaluateStatement(namedBlock.Body);
            case BoundTrapStatement:
                return null;
            case BoundEnumDeclaration:
                return null;
            case BoundLabeledStatement labeled:
                return EvaluateLabeled(labeled);
            case BoundBreakStatement breakStatement:
                throw new BreakSignal(breakStatement.Label);
            case BoundContinueStatement continueStatement:
                throw new ContinueSignal(continueStatement.Label);
            case BoundReturnStatement returnStatement:
                throw new ReturnSignal(returnStatement.Expression is null
                    ? null : EvaluateExpression(returnStatement.Expression));
            case BoundFunctionDeclaration:
                return null;
            default:
                throw new InvalidOperationException($"Unexpected bound statement {statement.Kind}.");
        }
    }

    private object? EvaluateExpression(BoundExpression expression) => expression switch
    {
        BoundErrorExpression => null,
        BoundLiteralExpression literal => literal.Value,
        BoundVariableExpression variable => session.GetVariable(variable.Variable.Name),
        BoundUnaryExpression unary => EvaluateUnaryExpression(unary),
        BoundBinaryExpression binary => EvaluateBinaryExpression(binary),
        BoundCallExpression call => EvaluateCall(call),
        BoundArrayExpression array => array.Elements.Select(EvaluateExpression).ToArray(),
        BoundHashtableExpression hashtable => EvaluateHashtable(hashtable),
        BoundMemberAccessExpression member => EvaluateMemberAccess(member),
        BoundAssignmentExpression assignment => EvaluateAssignment(assignment),
        BoundPostfixUnaryExpression postfix => EvaluatePostfix(postfix),
        BoundPipelineExpression pipeline => EvaluatePipeline(pipeline),
        BoundScriptBlockExpression scriptBlock => new Func<object?>(() => EvaluateScriptBlock(scriptBlock.Body)),
        BoundTypeExpression type => type.Type.ClrType,
        BoundCastExpression cast => ConvertValue(EvaluateExpression(cast.Expression), cast.Type.ClrType),
        BoundIndexExpression index => EvaluateIndex(index),
        BoundInvocationExpression invocation => EvaluateInvocation(invocation),
        BoundStaticMemberAccessExpression member => EvaluateStaticMemberAccess(member),
        BoundInvocationOperatorExpression invocation => EvaluateInvocationOperator(invocation),
        _ => throw new InvalidOperationException($"Unexpected bound expression {expression.Kind}."),
    };

    private object? EvaluateFor(BoundForStatement loop, string? label)
    {
        if (loop.Initializer is not null) _ = EvaluateExpression(loop.Initializer);
        object? result = null;
        while (loop.Condition is null || IsTrue(EvaluateExpression(loop.Condition)))
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            try { result = EvaluateStatement(loop.Body); }
            catch (ContinueSignal signal) when (MatchesLabel(signal.Label, label)) { }
            catch (BreakSignal signal) when (MatchesLabel(signal.Label, label)) { break; }
            if (loop.Iterator is not null) _ = EvaluateExpression(loop.Iterator);
        }
        return result;
    }

    private object? EvaluateWhile(BoundWhileStatement loop, string? label)
    {
        object? result = null;
        while (IsTrue(EvaluateExpression(loop.Condition)))
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            try { result = EvaluateStatement(loop.Body); }
            catch (ContinueSignal signal) when (MatchesLabel(signal.Label, label)) { continue; }
            catch (BreakSignal signal) when (MatchesLabel(signal.Label, label)) { break; }
        }
        return result;
    }

    private object? EvaluateForEach(BoundForEachStatement loop, string? label)
    {
        object? result = null;
        if (EvaluateExpression(loop.Collection) is not System.Collections.IEnumerable values) return null;
        foreach (var value in values)
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            session.SetVariableState(loop.Variable.Name, new(loop.Variable.Type, false, value));
            try { result = EvaluateStatement(loop.Body); }
            catch (ContinueSignal signal) when (MatchesLabel(signal.Label, label)) { continue; }
            catch (BreakSignal signal) when (MatchesLabel(signal.Label, label)) { break; }
        }
        return result;
    }

    private object? EvaluateDo(BoundDoStatement loop, string? label)
    {
        object? result = null;
        do
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            try { result = EvaluateStatement(loop.Body); }
            catch (ContinueSignal signal) when (MatchesLabel(signal.Label, label)) { }
            catch (BreakSignal signal) when (MatchesLabel(signal.Label, label)) { break; }
        }
        while (loop.IsUntil != IsTrue(EvaluateExpression(loop.Condition)));
        return result;
    }

    private object? EvaluateLabeled(BoundLabeledStatement labeled) => labeled.Statement switch
    {
        BoundForStatement loop => EvaluateFor(loop, labeled.Label),
        BoundDoStatement loop => EvaluateDo(loop, labeled.Label),
        BoundWhileStatement loop => EvaluateWhile(loop, labeled.Label),
        BoundForEachStatement loop => EvaluateForEach(loop, labeled.Label),
        BoundSwitchStatement switchStatement => EvaluateSwitch(switchStatement, labeled.Label),
        _ => EvaluateLabeledStatement(labeled),
    };

    private object? EvaluateLabeledStatement(BoundLabeledStatement labeled)
    {
        try { return EvaluateStatement(labeled.Statement); }
        catch (BreakSignal signal) when (MatchesLabel(signal.Label, labeled.Label)) { return null; }
    }

    private object? EvaluateSwitch(BoundSwitchStatement statement, string? label)
    {
        if (!SwitchMatcher.TryGetOptions(statement.Parameters, out var options, out var unsupportedParameter))
        {
            throw new InvalidOperationException($"Switch parameter '{unsupportedParameter}' is not supported.");
        }
        var output = new List<object?>();
        var saved = session.GetLocalVariableState(statement.CurrentItem.Name);
        try
        {
            var input = SwitchMatcher.GetInputEnumerator(EvaluateExpression(statement.Condition));
            using var inputLifetime = input as IDisposable;
            while (input.MoveNext())
            {
                session.CancellationToken.ThrowIfCancellationRequested();
                session.SetVariableState(
                    statement.CurrentItem.Name, new(TypeSymbol.Any, false, input.Current));
                var matched = false;
                try
                {
                    foreach (var clause in statement.Clauses)
                    {
                        var isMatch = clause.Label is BoundScriptBlockExpression predicate
                            ? PowerShellValueConverter.IsTrue(EvaluateScriptBlock(predicate.Body))
                            : SwitchMatcher.IsMatch(input.Current, EvaluateExpression(clause.Label!), options);
                        if (!isMatch)
                        {
                            continue;
                        }
                        matched = true;
                        EvaluateSwitchBody(clause.Body, output);
                    }
                    if (!matched && statement.DefaultBody is not null)
                    {
                        EvaluateSwitchBody(statement.DefaultBody, output);
                    }
                }
                catch (ContinueSignal signal) when (MatchesLabel(signal.Label, label))
                {
                    continue;
                }
                catch (BreakSignal signal) when (MatchesLabel(signal.Label, label))
                {
                    break;
                }
            }
        }
        finally
        {
            if (saved is null) session.RemoveVariable(statement.CurrentItem.Name);
            else session.SetVariableState(statement.CurrentItem.Name, saved);
        }
        return CollapseOutput(output);
    }

    private void EvaluateSwitchBody(BoundBlockStatement body, List<object?> output)
    {
        foreach (var child in body.Statements)
        {
            var value = EvaluateStatement(child);
            if (child is not (BoundVariableDeclaration or BoundAssignmentStatement or
                BoundFunctionDeclaration or BoundBreakStatement or BoundContinueStatement))
            {
                AppendCapturedOrSwitchOutput(output, value);
            }
        }
    }

    private void AppendCapturedOrSwitchOutput(List<object?> switchOutput, object? value)
    {
        AppendSwitchOutput(_outputCaptures.TryPeek(out var capture) ? capture : switchOutput, value);
    }

    private static void AppendSwitchOutput(List<object?> output, object? value)
    {
        if (value is null) return;
        if (value is string || value is not IEnumerable enumerable) output.Add(value);
        else output.AddRange(enumerable.Cast<object?>());
    }

    private object? EvaluateScriptBlock(BoundBlockStatement body)
    {
        var output = new List<object?>();
        var savedVariables = BoundVariableWrites.Collect(body)
            .Select(variable => variable.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                name => name,
                name => session.GetLocalVariableState(name),
                StringComparer.OrdinalIgnoreCase);
        _outputCaptures.Push(output);
        try
        {
            try
            {
                _ = EvaluateStatement(body);
            }
            catch (ReturnSignal signal)
            {
                AppendSwitchOutput(output, signal.Value);
            }
            return CollapseOutput(output);
        }
        finally
        {
            _ = _outputCaptures.Pop();
            foreach (var (name, state) in savedVariables)
            {
                RestoreRuntimeVariable(name, state);
            }
        }
    }

    private object? EvaluateTry(BoundTryStatement statement)
    {
        _protectedDepth++;
        try
        {
            return EvaluateStatement(statement.Body);
        }
        catch (ScriptThrowException signal)
        {
            return EvaluateCatch(statement, signal);
        }
        catch (Exception exception) when (IsRuntimeFailure(exception))
        {
            return EvaluateCatch(statement, ScriptThrowException.FromRuntime(exception));
        }
        finally
        {
            try
            {
                if (statement.FinallyBody is not null) _ = EvaluateStatement(statement.FinallyBody);
            }
            finally
            {
                _protectedDepth--;
            }
        }
    }

    private object? EvaluateCatch(BoundTryStatement statement, ScriptThrowException signal)
    {
        session.RecordError(signal, writeOutput: false);
        var clause = statement.Catches.FirstOrDefault(candidate => candidate.Types.Count == 0 ||
            candidate.Types.Any(type => type.ClrType.IsAssignableFrom(signal.CatchType)));
        if (clause is null) throw signal;
        var savedCurrentError = session.GetLocalVariableState("$_");
        var savedPsItem = session.GetLocalVariableState("$PSItem");
        session.SetVariableState("$_", new(TypeSymbol.Any, false, signal.ErrorRecord));
        session.SetVariableState("$PSItem", new(TypeSymbol.Any, false, signal.ErrorRecord));
        _caughtExceptions.Push(signal);
        try
        {
            return EvaluateStatement(clause.Body);
        }
        finally
        {
            _ = _caughtExceptions.Pop();
            RestoreRuntimeVariable("$_", savedCurrentError);
            RestoreRuntimeVariable("$PSItem", savedPsItem);
        }
    }

    private void RestoreRuntimeVariable(string name, VariableState? state)
    {
        if (state is null) session.RemoveVariable(name);
        else session.SetVariableState(name, state);
    }

    private static bool IsRuntimeFailure(Exception exception) =>
        RuntimeErrorFactory.IsCatchable(exception) && exception is not (
            BreakSignal or ContinueSignal or ReturnSignal or ExitSignal);

    private object? EvaluatePipeline(BoundPipelineExpression expression)
    {
        if (expression.Elements.Count == 0) return null;
        var result = expression.Elements[0] is BoundCallExpression firstCall
            ? EvaluateCall(firstCall, [], hasPipelineInput: false, preserveStream: true)
            : EvaluateExpression(expression.Elements[0]);
        for (var index = 1; index < expression.Elements.Count; index++)
        {
            result = expression.Elements[index] is BoundCallExpression call
                ? EvaluateCall(
                    call,
                    EnumeratePipelineInput(result),
                    hasPipelineInput: true,
                    preserveStream: true)
                : EvaluateExpression(expression.Elements[index]);
        }
        return result is PipelineStream stream ? CollapseOutput(stream.Values) : result;
    }

    private object? EvaluateAssignment(BoundAssignmentExpression expression)
    {
        var current = ReadTarget(expression.Target);
        var value = EvaluateExpression(expression.Expression);
        value = expression.OperatorKind switch
        {
            SyntaxKind.EqualsToken => value,
            SyntaxKind.PlusEqualsToken => ApplyBinary(current, SyntaxKind.PlusToken, value),
            SyntaxKind.MinusEqualsToken => ApplyBinary(current, SyntaxKind.MinusToken, value),
            SyntaxKind.StarEqualsToken => ApplyBinary(current, SyntaxKind.StarToken, value),
            SyntaxKind.SlashEqualsToken => ApplyBinary(current, SyntaxKind.SlashToken, value),
            _ => value,
        };
        WriteTarget(expression.Target, value);
        return value;
    }

    private object? EvaluatePostfix(BoundPostfixUnaryExpression expression)
    {
        var value = ReadTarget(expression.Operand);
        var updated = ApplyBinary(value, expression.OperatorKind == SyntaxKind.PlusPlusToken
            ? SyntaxKind.PlusToken : SyntaxKind.MinusToken, 1L);
        WriteTarget(expression.Operand, updated);
        return value;
    }

    private object? EvaluateCall(BoundCallExpression expression) =>
        EvaluateCall(expression, [], hasPipelineInput: false, preserveStream: false);

    private object? EvaluateCall(
        BoundCallExpression expression,
        IEnumerable<object?> pipelineInput,
        bool hasPipelineInput,
        bool preserveStream)
    {
        var arguments = expression.ParameterArguments.Count == 0
            ? expression.Arguments.Select(EvaluateExpression).ToArray()
            : [];
        var parameterValues = expression.ParameterArguments.ToDictionary(
            argument => argument.Parameter.Name,
            argument => EvaluateExpression(argument.Value),
            StringComparer.OrdinalIgnoreCase);
        var explicitArguments = expression.ParameterArguments.Count == 0
            ? arguments
            : expression.ParameterArguments.Select(argument =>
                parameterValues[argument.Parameter.Name]).ToArray();
        var explicitParameterNames = expression.ParameterArguments.Count == 0
            ? Enumerable.Repeat<string?>(null, explicitArguments.Length).ToArray()
            : expression.ParameterArguments.Select(argument =>
                argument.SuppliedName ?? argument.Parameter.Name).ToArray();
        if (!_functions.TryGetValue(expression.Name, out var function))
        {
            if (!session.TryInvokeCommand(
                expression.Name,
                explicitArguments,
                explicitParameterNames,
                pipelineInput,
                hasPipelineInput,
                out var commandResult))
            {
                return null;
            }
            return preserveStream
                ? new PipelineStream(commandResult.Output)
                : CollapseOutput(commandResult.Output);
        }
        var bindingTable = _runtimeParameters[function.Function.Name];
        if (hasPipelineInput && bindingTable.AcceptsPipelineInput)
        {
            return new PipelineStream(InvokeFunctionPipeline(
                function,
                bindingTable,
                explicitArguments,
                explicitParameterNames,
                pipelineInput));
        }
        if (hasPipelineInput && expression.ParameterArguments.Count == 0)
        {
            arguments = [.. pipelineInput, .. arguments];
        }
        return EvaluateFunction(
            function,
            arguments,
            parameterValues,
            usePositionalArguments: expression.ParameterArguments.Count == 0);
    }

    private IEnumerable<object?> InvokeFunctionPipeline(
        BoundFunctionDeclaration function,
        RuntimeParameterBindingTable bindingTable,
        IReadOnlyList<object?> explicitArguments,
        IReadOnlyList<string?> explicitParameterNames,
        IEnumerable<object?> pipelineInput)
    {
        foreach (var pipelineValue in pipelineInput)
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            if (!PipelineParameterBinder.TryBind(
                "function",
                function.Function.Name,
                bindingTable,
                explicitArguments,
                explicitParameterNames,
                hasPipelineInput: true,
                pipelineValue,
                out var arguments,
                out var parameterNames,
                out _,
                out var error))
            {
                session.ReportError(error!);
                continue;
            }
            var parameterValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < arguments.Length; index++)
            {
                parameterValues[parameterNames[index]!] = arguments[index];
            }
            var output = EvaluateFunction(function, [], parameterValues, usePositionalArguments: false);
            foreach (var item in EnumeratePipelineInput(output))
            {
                session.CancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }
    }

    private object? EvaluateFunction(
        BoundFunctionDeclaration function,
        object?[] arguments,
        Dictionary<string, object?> parameterValues,
        bool usePositionalArguments)
    {
        using var publicationScope = session.EnterFunctionPublicationScope(function.Function.Name);
        var supplied = function.Parameters.Select((parameter, index) =>
            parameterValues.ContainsKey(parameter.Name) ||
            usePositionalArguments && index < arguments.Length).ToArray();
        var parameterSets = function.Parameters.Select(parameter => parameter.ParameterSets).ToArray();
        var mandatoryParameters = function.Parameters.Select(parameter => parameter.IsMandatory).ToArray();
        var setNames = ParameterSetResolver.GetSetNames(
            parameterSets, function.Function.DefaultParameterSetName);
        var resolution = ParameterSetResolver.Resolve(
            setNames,
            parameterSets,
            mandatoryParameters,
            supplied,
            function.Function.DefaultParameterSetName,
            out var selectedSetName);
        if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
        {
            throw RuntimeErrorFactory.Binding(resolution == ParameterSetResolution.NoMatch
                ? $"Arguments do not match any parameter set for function '{function.Function.Name}'."
                : $"Parameter set cannot be resolved for function '{function.Function.Name}' using the specified arguments.");
        }
        var saved = new Dictionary<string, VariableState?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < function.Parameters.Count; index++)
        {
            var parameter = function.Parameters[index];
            saved[parameter.Name] = session.GetLocalVariableState(parameter.Name);
        }

        try
        {
            var convertedArguments = new object?[function.Parameters.Count];
            for (var index = 0; index < function.Parameters.Count; index++)
            {
                var parameter = function.Parameters[index];
                if (!supplied[index]) continue;
                _ = parameterValues.TryGetValue(parameter.Name, out var namedValue);
                var argumentValue = parameterValues.ContainsKey(parameter.Name)
                    ? namedValue
                    : arguments[index];
                if (!PowerShellValueConverter.TryConvert(argumentValue, parameter.Type, out var converted))
                {
                    throw RuntimeErrorFactory.Binding(PowerShellValueConverter.CreateBindingError(
                        "function", function.Function.Name, parameter.Name, argumentValue, parameter.Type));
                }
                if (!ParameterValidator.TryValidate(
                    "function",
                    function.Function.Name,
                    parameter.Name,
                    converted,
                    parameter.Validations,
                    out var validationError))
                {
                    throw RuntimeErrorFactory.Binding(validationError!);
                }
                convertedArguments[index] = converted;
            }
            for (var index = 0; index < function.Parameters.Count; index++)
            {
                var parameter = function.Parameters[index];
                if (!supplied[index] && ParameterSetResolver.IsMandatory(
                    index, selectedSetName, parameterSets, mandatoryParameters))
                {
                    throw RuntimeErrorFactory.Binding(
                        $"Missing mandatory parameter '{parameter.Name}' for function '{function.Function.Name}'.");
                }
                _ = PowerShellValueConverter.TryConvert(null, parameter.Type, out var omittedValue);
                session.SetVariableState(parameter.Name, new(
                    parameter.Type,
                    parameter.Type != Semantics.TypeSymbol.Any,
                    supplied[index] ? convertedArguments[index] : omittedValue));
            }
            for (var index = 0; index < function.Parameters.Count; index++)
            {
                if (supplied[index] || index >= function.ParameterMetadata.Count ||
                    function.ParameterMetadata[index].DefaultValue is not { } defaultValue)
                {
                    continue;
                }
                var parameter = function.Parameters[index];
                var value = EvaluateExpression(defaultValue);
                if (!PowerShellValueConverter.TryConvert(value, parameter.Type, out var converted))
                {
                    throw RuntimeErrorFactory.Binding(PowerShellValueConverter.CreateBindingError(
                        "function", function.Function.Name, parameter.Name, value, parameter.Type));
                }
                session.SetVariableState(parameter.Name, new(
                    parameter.Type,
                    parameter.Type != Semantics.TypeSymbol.Any,
                    converted));
            }
            return EvaluateStatement(function.Body);
        }
        catch (ReturnSignal signal)
        {
            return signal.Value;
        }
        finally
        {
            foreach (var (name, value) in saved)
            {
                if (value is null)
                {
                    session.RemoveVariable(name);
                }
                else
                {
                    session.SetVariableState(name, value);
                }
            }
        }
    }

    private static IEnumerable<object?> EnumeratePipelineInput(object? value) => value switch
    {
        null => [],
        PipelineStream stream => stream.Values,
        string => [value],
        System.Collections.IEnumerable enumerable => enumerable.Cast<object?>(),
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

    private object? EvaluateStatements(IReadOnlyList<BoundStatement> statements)
    {
        object? result = null;
        foreach (var statement in statements)
        {
            object? statementResult;
            try
            {
                statementResult = EvaluateStatement(statement);
            }
            catch (ScriptThrowException exception) when (
                _protectedDepth == 0 && exception.TerminationKind == ErrorTerminationKind.Statement)
            {
                session.RecordError(exception, writeOutput: true);
                continue;
            }
            catch (Exception exception) when (_protectedDepth == 0 && IsRuntimeFailure(exception))
            {
                session.RecordError(ScriptThrowException.FromRuntime(exception), writeOutput: true);
                continue;
            }
            if (statement is not (BoundVariableDeclaration or BoundAssignmentStatement or
                BoundFunctionDeclaration or BoundBreakStatement or BoundContinueStatement))
            {
                result = statementResult;
                if (_outputCaptures.TryPeek(out var capture))
                {
                    AppendSwitchOutput(capture, statementResult);
                }
            }
        }
        return _outputCaptures.Count == 0 ? result : null;
    }

    private System.Collections.Hashtable EvaluateHashtable(BoundHashtableExpression expression)
    {
        var result = new System.Collections.Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in expression.Entries)
        {
            result[entry.Key] = EvaluateExpression(entry.Value);
        }
        return result;
    }

    private object? EvaluateMemberAccess(BoundMemberAccessExpression expression)
    {
        var receiver = EvaluateExpression(expression.Receiver);
        return receiver?.GetType().GetProperty(
            expression.Name,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.IgnoreCase)?.GetValue(receiver);
    }

    private object? EvaluateStaticMemberAccess(BoundStaticMemberAccessExpression expression)
    {
        var type = EvaluateExpression(expression.Receiver) as Type;
        return type?.GetProperty(expression.Name,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.IgnoreCase)?.GetValue(null);
    }

    private object? EvaluateIndex(BoundIndexExpression expression)
    {
        var receiver = EvaluateExpression(expression.Receiver);
        var index = EvaluateExpression(expression.Index);
        return receiver switch
        {
            Array array => array.GetValue(Convert.ToInt32(index, System.Globalization.CultureInfo.InvariantCulture)),
            System.Collections.IList list => list[Convert.ToInt32(index, System.Globalization.CultureInfo.InvariantCulture)],
            System.Collections.IDictionary dictionary when index is not null => dictionary[index],
            string text => text[Convert.ToInt32(index, System.Globalization.CultureInfo.InvariantCulture)].ToString(),
            _ => null,
        };
    }

    private object? EvaluateInvocation(BoundInvocationExpression expression)
    {
        var arguments = expression.Arguments.Select(EvaluateExpression).ToArray();
        if (expression.Target is BoundMemberAccessExpression member)
        {
            var receiver = EvaluateExpression(member.Receiver);
            return InvokeBestMethod(receiver?.GetType(), receiver, member.Name, arguments,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.IgnoreCase);
        }
        if (expression.Target is BoundStaticMemberAccessExpression staticMember)
        {
            var type = EvaluateExpression(staticMember.Receiver) as Type;
            return InvokeBestMethod(type, null, staticMember.Name, arguments,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.IgnoreCase);
        }
        return EvaluateExpression(expression.Target) is Delegate callable
            ? callable.DynamicInvoke(arguments)
            : null;
    }

    private object? EvaluateInvocationOperator(BoundInvocationOperatorExpression expression)
    {
        var target = EvaluateExpression(expression.Command);
        if (target is Delegate callable)
        {
            return callable.DynamicInvoke(expression.Arguments.Select(EvaluateExpression).ToArray());
        }
        return null;
    }

    private static object? InvokeBestMethod(
        Type? type, object? receiver, string name, object?[] arguments,
        System.Reflection.BindingFlags flags)
    {
        if (type is null) return null;
        foreach (var method in type.GetMethods(flags).Where(method =>
            method.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            method.GetParameters().Length == arguments.Length))
        {
            try
            {
                var parameters = method.GetParameters();
                var converted = arguments.Select((argument, index) =>
                    ConvertValue(argument, parameters[index].ParameterType)).ToArray();
                try
                {
                    return method.Invoke(receiver, converted);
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
        throw new MissingMethodException(type.FullName, name);
    }

    private object? ReadTarget(BoundExpression target) => target switch
    {
        BoundVariableExpression variable => session.GetVariable(variable.Variable.Name),
        BoundIndexExpression index => EvaluateIndex(index),
        BoundMemberAccessExpression member => EvaluateMemberAccess(member),
        _ => null,
    };

    private void WriteTarget(BoundExpression target, object? value)
    {
        switch (target)
        {
            case BoundVariableExpression variable:
                session.SetVariableState(variable.Variable.Name, new(
                    variable.Type,
                    session.GetVariableState(variable.Variable.Name)?.IsExplicitlyTyped ?? false,
                    value));
                break;
            case BoundIndexExpression index:
                var receiver = EvaluateExpression(index.Receiver);
                var key = EvaluateExpression(index.Index);
                if (receiver is System.Collections.IDictionary dictionary && key is not null) dictionary[key] = value;
                else if (receiver is System.Collections.IList list)
                    list[Convert.ToInt32(key, System.Globalization.CultureInfo.InvariantCulture)] = value;
                break;
            case BoundMemberAccessExpression member:
                var instance = EvaluateExpression(member.Receiver);
                instance?.GetType().GetProperty(member.Name,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.IgnoreCase)?.SetValue(instance, value);
                break;
        }
    }

    private static object? ConvertValue(object? value, Type type)
    {
        if (value is null || type.IsInstanceOfType(value)) return value;
        try
        {
            if (type.IsEnum) return Enum.Parse(type, Convert.ToString(value,
                System.Globalization.CultureInfo.InvariantCulture)!, true);
            return Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidCastException(
                $"Cannot convert value '{value}' to type '{type.FullName}'.", exception);
        }
    }

    private static bool MatchesLabel(string? signalLabel, string? loopLabel) =>
        signalLabel is null || loopLabel is not null && signalLabel.Equals(loopLabel, StringComparison.OrdinalIgnoreCase);

    private static bool IsTrue(object? value) => PowerShellValueConverter.IsTrue(value);

    private sealed class BreakSignal(string? label) : Exception
    {
        public string? Label { get; } = label;
    }
    private sealed class ContinueSignal(string? label) : Exception
    {
        public string? Label { get; } = label;
    }
    private sealed class ReturnSignal(object? value) : Exception
    {
        public object? Value { get; } = value;
    }

    private sealed class ExitSignal(object? value) : Exception
    {
        public object? Value { get; } = value;
    }

    private object? EvaluateUnaryExpression(BoundUnaryExpression expression)
    {
        if (expression.OperatorKind is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
        {
            var current = ReadTarget(expression.Operand);
            var updated = ApplyBinary(current, expression.OperatorKind == SyntaxKind.PlusPlusToken
                ? SyntaxKind.PlusToken : SyntaxKind.MinusToken, 1L);
            WriteTarget(expression.Operand, updated);
            return updated;
        }
        var operand = (long)EvaluateExpression(expression.Operand)!;
        return expression.OperatorKind switch
        {
            SyntaxKind.PlusToken => operand,
            SyntaxKind.MinusToken => checked(-operand),
            _ => throw new InvalidOperationException($"Unexpected unary operator {expression.OperatorKind}."),
        };
    }

    private object? EvaluateBinaryExpression(BoundBinaryExpression expression)
    {
        var left = EvaluateExpression(expression.Left);
        var right = EvaluateExpression(expression.Right);

        return ApplyBinary(left, expression.OperatorKind, right);
    }

    private static object? ApplyBinary(object? left, SyntaxKind operatorKind, object? right)
    {
        if (operatorKind is SyntaxKind.EqualsEqualsToken or SyntaxKind.NotEqualsToken)
        {
            var equal = Equals(left, right);
            return operatorKind == SyntaxKind.EqualsEqualsToken ? equal : !equal;
        }
        if (operatorKind == SyntaxKind.AndToken) return IsTrue(left) && IsTrue(right);
        if (operatorKind == SyntaxKind.OrToken) return IsTrue(left) || IsTrue(right);

        if (left is string leftString && right is string rightString)
        {
            if (operatorKind == SyntaxKind.PlusToken) return string.Concat(leftString, rightString);
            var comparison = string.Compare(leftString, rightString, StringComparison.OrdinalIgnoreCase);
            return operatorKind switch
            {
                SyntaxKind.LessToken => comparison < 0,
                SyntaxKind.LessOrEqualsToken => comparison <= 0,
                SyntaxKind.GreaterToken => comparison > 0,
                SyntaxKind.GreaterOrEqualsToken => comparison >= 0,
                SyntaxKind.MatchToken => System.Text.RegularExpressions.Regex.IsMatch(leftString, rightString),
                _ => null,
            };
        }

        var leftInteger = (long)left!;
        var rightInteger = (long)right!;
        return operatorKind switch
        {
            SyntaxKind.PlusToken => checked(leftInteger + rightInteger),
            SyntaxKind.MinusToken => checked(leftInteger - rightInteger),
            SyntaxKind.StarToken => checked(leftInteger * rightInteger),
            SyntaxKind.SlashToken => leftInteger / rightInteger,
            SyntaxKind.LessToken => leftInteger < rightInteger,
            SyntaxKind.LessOrEqualsToken => leftInteger <= rightInteger,
            SyntaxKind.GreaterToken => leftInteger > rightInteger,
            SyntaxKind.GreaterOrEqualsToken => leftInteger >= rightInteger,
            SyntaxKind.RangeToken => CreateRange(leftInteger, rightInteger),
            _ => throw new InvalidOperationException($"Unexpected binary operator {operatorKind}."),
        };
    }

    private static object?[] CreateRange(long start, long end)
    {
        var length = checked((int)(Math.Abs(checked(end - start)) + 1));
        var step = start <= end ? 1L : -1L;
        return Enumerable.Range(0, length).Select(index => (object?)(start + index * step)).ToArray();
    }
}
