using Pwr.Language.Diagnostics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;
using Pwr.Language.Text;

namespace Pwr.Language.Semantics.Analysis;

internal sealed class SemanticModelBuilder(ISemanticResolver? resolver)
{
    private readonly Dictionary<SyntaxNode, TypeSymbol> _types =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, SemanticSymbol> _symbols =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<SemanticOccurrence> _occurrences = [];
    private Dictionary<string, VariableState> _variables =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FunctionBinding> _functions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TypeSymbol> _observedVariableShapes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _shapeObservationCandidates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly DiagnosticBag _diagnostics = new();
    private readonly Dictionary<SemanticSymbol, FunctionDeclarationSyntax> _controlFlowSources =
        new(ReferenceEqualityComparer.Instance);
    private int _scopeDepth;
    private int _loopDepth;
    private bool _hasPipelineInput;
    private List<TypeSymbol>? _currentFunctionOutputs;

    public SemanticModel Build(SyntaxTree syntaxTree)
    {
        DeclareFunctions(syntaxTree.Root.Statements);
        foreach (var function in syntaxTree.Root.Statements.OfType<FunctionDeclarationSyntax>())
        {
            BindFunction(function);
        }

        foreach (var paramBlock in syntaxTree.Root.Statements.OfType<ParamBlockSyntax>())
        {
            BindParameters(paramBlock.Parameters);
        }

        foreach (var statement in syntaxTree.Root.Statements)
        {
            if (statement is not FunctionDeclarationSyntax)
            {
                BindStatement(statement);
            }
        }

        return new SemanticModel(
            _types,
            _symbols,
            _occurrences,
            _variables.ToDictionary(pair => pair.Key, pair => pair.Value.FlowType, StringComparer.OrdinalIgnoreCase),
            [.. _diagnostics],
            _controlFlowSources);
    }

    private void BindStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case LetStatementSyntax declaration:
                BindDeclaration(declaration);
                break;
            case AssignmentStatementSyntax assignment:
                BindAssignment(assignment);
                break;
            case FunctionDeclarationSyntax function:
                _ = function;
                break;
            case ParamBlockSyntax:
                break;
            case ExpressionStatementSyntax expression:
                var outputType = BindExpression(expression.Expression);
                AddFunctionOutput(outputType);
                break;
            case ReturnStatementSyntax returnStatement:
                BindReturn(returnStatement);
                break;
            case IfStatementSyntax ifStatement:
                BindIf(ifStatement);
                break;
            case WhileStatementSyntax whileStatement:
                BindWhile(whileStatement);
                break;
            case ForEachStatementSyntax forEachStatement:
                BindForEach(forEachStatement);
                break;
            case BreakStatementSyntax breakStatement:
                BindLoopControl(breakStatement, breakStatement.BreakKeyword);
                break;
            case ContinueStatementSyntax continueStatement:
                BindLoopControl(continueStatement, continueStatement.ContinueKeyword);
                break;
            case ForStatementSyntax forStatement:
                BindFor(forStatement);
                break;
            case DoStatementSyntax doStatement:
                BindDo(doStatement);
                break;
            case SwitchStatementSyntax switchStatement:
                BindSwitch(switchStatement);
                break;
            case TryStatementSyntax tryStatement:
                BindTry(tryStatement);
                break;
            case ThrowStatementSyntax throwStatement:
                if (throwStatement.Expression is not null) _ = BindExpression(throwStatement.Expression);
                _types[throwStatement] = TypeSymbol.Void;
                break;
            case ExitStatementSyntax exitStatement:
                if (exitStatement.Expression is not null) _ = BindExpression(exitStatement.Expression);
                _types[exitStatement] = TypeSymbol.Void;
                break;
            case LabeledStatementSyntax labeled:
                BindStatement(labeled.Statement);
                _types[labeled] = TypeSymbol.Void;
                break;
            case UsingStatementSyntax usingStatement:
                _types[usingStatement] = TypeSymbol.Void;
                break;
            case NamedBlockStatementSyntax namedBlock:
                foreach (var child in namedBlock.Body.Statements) BindStatement(child);
                _types[namedBlock] = TypeSymbol.Void;
                break;
            case TrapStatementSyntax trap:
                if (trap.TypeConstraint is not null)
                {
                    var type = ResolveTypeConstraint(trap.TypeConstraint);
                    _types[trap.TypeConstraint] = type;
                    _types[trap.TypeConstraint.Name] = type;
                }
                foreach (var child in trap.Body.Statements) BindStatement(child);
                _types[trap] = TypeSymbol.Void;
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    if (member.Value is not null)
                    {
                        var valueType = BindExpression(member.Value);
                        if (valueType != TypeSymbol.Int && valueType != TypeSymbol.Error)
                            _diagnostics.Report(member.Value.Span, "An enum member value must be an integer.");
                    }
                    _types[member] = TypeSymbol.Int;
                    _types[member.Name] = TypeSymbol.Int;
                }
                _types[enumDeclaration] = TypeSymbol.Void;
                break;
        }
    }

    private void BindFor(ForStatementSyntax statement)
    {
        if (statement.Initializer is not null) _ = BindExpression(statement.Initializer);
        if (statement.Condition is not null) _ = BindExpression(statement.Condition);
        _loopDepth++;
        try { foreach (var child in statement.Body.Statements) BindStatement(child); }
        finally { _loopDepth--; }
        if (statement.Iterator is not null) _ = BindExpression(statement.Iterator);
        _types[statement] = TypeSymbol.Void;
    }

    private void BindDo(DoStatementSyntax statement)
    {
        _loopDepth++;
        try { foreach (var child in statement.Body.Statements) BindStatement(child); }
        finally { _loopDepth--; }
        _ = BindExpression(statement.Condition);
        _types[statement] = TypeSymbol.Void;
    }

    private void BindSwitch(SwitchStatementSyntax statement)
    {
        _ = BindExpression(statement.Condition);
        var currentItem = new SemanticSymbol("$_", SemanticSymbolKind.Variable, TypeSymbol.Any);
        var previousCurrentItem = _variables.GetValueOrDefault("$_");
        var previousPsItem = _variables.GetValueOrDefault("$PSItem");
        _variables["$_"] = new VariableState(currentItem, TypeSymbol.Any);
        _variables["$PSItem"] = new VariableState(currentItem, TypeSymbol.Any);
        _loopDepth++;
        try
        {
            foreach (var clause in statement.Clauses)
            {
                if (clause.Label is not null) _ = BindExpression(clause.Label);
                foreach (var child in clause.Body.Statements) BindStatement(child);
            }
        }
        finally
        {
            _loopDepth--;
            RestoreVariable("$_", previousCurrentItem);
            RestoreVariable("$PSItem", previousPsItem);
        }
        Record(statement, TypeSymbol.Void, currentItem);
    }

    private void RestoreVariable(string name, VariableState? state)
    {
        if (state is null) _variables.Remove(name);
        else _variables[name] = state;
    }

    private void BindTry(TryStatementSyntax statement)
    {
        foreach (var child in statement.Body.Statements) BindStatement(child);
        foreach (var clause in statement.Catches)
        {
            foreach (var constraint in clause.Types)
            {
                var type = ResolveTypeConstraint(constraint);
                _types[constraint] = type;
                _types[constraint.Name] = type;
            }
            var currentError = new SemanticSymbol("$_", SemanticSymbolKind.Variable, TypeSymbol.Any);
            var previousCurrentError = _variables.GetValueOrDefault("$_");
            var previousPsItem = _variables.GetValueOrDefault("$PSItem");
            _variables["$_"] = new VariableState(currentError, TypeSymbol.Any);
            _variables["$PSItem"] = new VariableState(currentError, TypeSymbol.Any);
            try
            {
                foreach (var child in clause.Body.Statements) BindStatement(child);
            }
            finally
            {
                RestoreVariable("$_", previousCurrentError);
                RestoreVariable("$PSItem", previousPsItem);
            }
            Record(clause, TypeSymbol.Any, currentError);
        }
        if (statement.FinallyClause is not null)
            foreach (var child in statement.FinallyClause.Body.Statements) BindStatement(child);
        _types[statement] = TypeSymbol.Void;
    }

    private TypeSymbol ResolveTypeConstraint(TypeConstraintSyntax constraint)
    {
        var name = constraint.Name.Text;
        var type = TypeSymbol.Lookup(name);
        if (type is not null || resolver is not null && resolver.TryResolveType(name, out type)) return type;
        _diagnostics.Report(constraint.Name.Span, $"Unknown type '{name}'.");
        return TypeSymbol.Error;
    }

    private void BindWhile(WhileStatementSyntax statement)
    {
        var conditionType = BindExpression(statement.Condition);
        var incoming = CloneVariables(_variables);
        _variables = CloneVariables(incoming);
        _loopDepth++;
        try
        {
            foreach (var bodyStatement in statement.Body.Statements)
            {
                BindStatement(bodyStatement);
            }
        }
        finally
        {
            _loopDepth--;
        }

        _variables = MergeBranches(incoming, [incoming, _variables]);
        _types[statement] = conditionType == TypeSymbol.Error ? TypeSymbol.Error : TypeSymbol.Void;
    }

    private void BindForEach(ForEachStatementSyntax statement)
    {
        var collectionType = BindExpression(statement.Collection);
        var elementType = collectionType.ElementType ?? TypeSymbol.Any;
        var incoming = CloneVariables(_variables);
        _variables = CloneVariables(incoming);
        if (_variables.TryGetValue(statement.Variable.Text, out var state))
        {
            state.FlowType = elementType;
        }
        else
        {
            var symbol = new SemanticSymbol(
                statement.Variable.Text,
                SemanticSymbolKind.Variable,
                TypeSymbol.Any,
                statement.Variable.Span);
            state = new VariableState(symbol, elementType);
            _variables.Add(symbol.Name, state);
        }

        Record(statement.Variable, elementType, state.Symbol);
        AddOccurrence(
            state.Symbol,
            statement.Variable.Span,
            elementType,
            state.Symbol.DeclarationSpan == statement.Variable.Span
                ? SemanticOccurrenceRole.Declaration
                : SemanticOccurrenceRole.Write);

        _loopDepth++;
        try
        {
            foreach (var bodyStatement in statement.Body.Statements)
            {
                BindStatement(bodyStatement);
            }
        }
        finally
        {
            _loopDepth--;
        }

        _variables = MergeBranches(incoming, [incoming, _variables]);
        _types[statement] = collectionType == TypeSymbol.Error ? TypeSymbol.Error : TypeSymbol.Void;
    }

    private void BindLoopControl(StatementSyntax statement, SyntaxToken keyword)
    {
        if (_loopDepth == 0)
        {
            _diagnostics.Report(keyword.Span, $"'{keyword.Text}' is only valid inside a loop.");
        }

        _types[statement] = TypeSymbol.Void;
    }

    private void BindIf(IfStatementSyntax statement)
    {
        var incoming = CloneVariables(_variables);
        var branches = new List<Dictionary<string, VariableState>>(statement.Clauses.Count + 1);
        foreach (var clause in statement.Clauses)
        {
            _variables = CloneVariables(incoming);
            var conditionType = BindExpression(clause.Condition);
            _types[clause] = conditionType;
            foreach (var bodyStatement in clause.Body.Statements)
            {
                BindStatement(bodyStatement);
            }

            branches.Add(_variables);
        }

        if (statement.ElseClause is not null)
        {
            _variables = CloneVariables(incoming);
            foreach (var bodyStatement in statement.ElseClause.Body.Statements)
            {
                BindStatement(bodyStatement);
            }

            branches.Add(_variables);
        }
        else
        {
            branches.Add(incoming);
        }

        _variables = MergeBranches(incoming, branches);
        _types[statement] = TypeSymbol.Void;
    }

    private static Dictionary<string, VariableState> CloneVariables(
        IReadOnlyDictionary<string, VariableState> variables) =>
        variables.ToDictionary(
            pair => pair.Key,
            pair => new VariableState(pair.Value.Symbol, pair.Value.FlowType),
            StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, VariableState> MergeBranches(
        IReadOnlyDictionary<string, VariableState> incoming,
        IReadOnlyList<Dictionary<string, VariableState>> branches)
    {
        var result = new Dictionary<string, VariableState>(StringComparer.OrdinalIgnoreCase);
        var names = branches
            .SelectMany(branch => branch.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var states = branches
                .Select(branch => branch.GetValueOrDefault(name))
                .ToArray();
            var present = states.Where(state => state is not null).ToArray();
            var symbol = incoming.TryGetValue(name, out var existing)
                ? existing.Symbol
                : present[0]!.Symbol;
            var type = present.Length == branches.Count
                ? MergeBranchTypes(present.Select(state => state!.FlowType).ToArray())
                : TypeSymbol.Any;
            result.Add(name, new VariableState(symbol, type));
        }

        return result;
    }

    private static TypeSymbol MergeBranchTypes(TypeSymbol[] types)
    {
        if (types.All(type => type == types[0]))
        {
            return types[0];
        }

        if (types.All(type => type.ElementType is not null))
        {
            var concreteElements = types
                .Select(type => type.ElementType!)
                .Where(type => type != TypeSymbol.Any)
                .ToArray();
            var elementType = concreteElements.Length == 0
                ? TypeSymbol.Any
                : MergeElementTypes(concreteElements);
            return new TypeSymbol($"{elementType.Name}[]", typeof(object[]), ElementType: elementType);
        }

        return TypeSymbol.Any;
    }

    private void DeclareFunctions(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var function in statements.OfType<FunctionDeclarationSyntax>())
        {
            var parameters = GetFunctionParameters(function);
            var parameterBindings = parameters
                .Select(parameter => new ParameterBinding(parameter, CreateParameterSymbol(parameter)))
                .ToArray();
            ValidateParameterAliases(function.Name.Text, parameterBindings);
            var defaultParameterSetName = GetDefaultParameterSetName(function);
            var signature = $"{function.Name.Text}({string.Join(", ", parameters.Select(GetParameterSignature))})";
            var symbol = new SemanticSymbol(
                function.Name.Text,
                SemanticSymbolKind.Function,
                TypeSymbol.Any,
                function.Name.Span,
                displayType: TypeSymbol.Any.Name,
                module: "script",
                signature: signature,
                parameters: parameterBindings.Select(binding => binding.Symbol).ToArray(),
                defaultParameterSetName: defaultParameterSetName);
            if (!_functions.TryAdd(symbol.Name, new FunctionBinding(function, symbol, parameterBindings)))
            {
                _diagnostics.Report(function.Name.Span, $"Function '{symbol.Name}' is already declared.");
            }
        }
    }

    private void BindFunction(FunctionDeclarationSyntax function)
    {
        var binding = _functions[function.Name.Text];
        var symbol = binding.Symbol;
        Record(function, TypeSymbol.Any, symbol);
        Record(function.Name, TypeSymbol.Any, symbol);

        var outerVariables = _variables;
        var outerOutputs = _currentFunctionOutputs;
        _variables = new Dictionary<string, VariableState>(StringComparer.OrdinalIgnoreCase);
        _currentFunctionOutputs = [];
        _scopeDepth++;
        try
        {
            BindParameters(binding.Parameters);

            foreach (var statement in function.Body.Statements)
            {
                BindStatement(statement);
            }
        }
        finally
        {
            var outputType = InferFunctionOutput(_currentFunctionOutputs);
            symbol.Type = outputType;
            symbol.DisplayType = outputType.Name;
            symbol.Signature = $"{symbol.Signature}: {outputType.Name}";
            Record(function, outputType, symbol);
            Record(function.Name, outputType, symbol);
            AddOccurrence(symbol, function.Name.Span, outputType, SemanticOccurrenceRole.Declaration);
            _controlFlowSources[symbol] = function;
            _scopeDepth--;
            _variables = outerVariables;
            _currentFunctionOutputs = outerOutputs;
        }
    }

    private void BindReturn(ReturnStatementSyntax returnStatement)
    {
        var type = returnStatement.Expression is null
            ? TypeSymbol.Void
            : BindExpression(returnStatement.Expression);
        _types[returnStatement] = type;
        AddFunctionOutput(type);
    }

    private void AddFunctionOutput(TypeSymbol type)
    {
        if (_currentFunctionOutputs is not null &&
            type != TypeSymbol.Void && type != TypeSymbol.Null && type != TypeSymbol.Error)
        {
            _currentFunctionOutputs.Add(type);
        }
    }

    private static TypeSymbol InferFunctionOutput(List<TypeSymbol> outputs)
    {
        if (outputs.Count == 0)
        {
            return TypeSymbol.Void;
        }

        var first = outputs[0];
        return outputs.All(type => type == first) ? first : TypeSymbol.Any;
    }

    private void BindParameters(IReadOnlyList<ParameterSyntax> parameters)
    {
        var bindings = parameters
            .Select(parameter => new ParameterBinding(parameter, CreateParameterSymbol(parameter)))
            .ToArray();
        BindParameters(bindings);
    }

    private void BindParameters(IReadOnlyList<ParameterBinding> parameters)
    {
        foreach (var binding in parameters)
        {
            var parameter = binding.Syntax;
            var parameterSymbol = binding.Symbol;
            var type = parameterSymbol.Type;
            if (!_variables.TryAdd(
                parameterSymbol.Name,
                new VariableState(parameterSymbol, type)))
            {
                _diagnostics.Report(
                    parameter.Variable.Span,
                    $"Parameter '{parameterSymbol.Name}' is already declared.");
                parameterSymbol = _variables[parameterSymbol.Name].Symbol;
                type = parameterSymbol.Type;
            }

            Record(parameter, type, parameterSymbol);
            Record(parameter.Variable, type, parameterSymbol);
            if (parameter.TypeConstraint is not null)
            {
                _types[parameter.TypeConstraint] = type;
                _types[parameter.TypeConstraint.Name] = type;
            }

            AddOccurrence(
                parameterSymbol,
                parameter.Variable.Span,
                type,
                SemanticOccurrenceRole.Declaration);

            if (parameter.DefaultValue is not null)
            {
                var defaultType = BindExpression(parameter.DefaultValue);
                if (type != TypeSymbol.Any && defaultType != TypeSymbol.Error &&
                    !CanAssign(type, defaultType))
                {
                    _diagnostics.Report(parameter.DefaultValue.Span,
                        $"Default value of type '{defaultType.Name}' cannot be assigned to parameter '{parameterSymbol.Name}' of type '{type.Name}'.");
                }
            }
        }
    }

    private SemanticSymbol CreateParameterSymbol(ParameterSyntax parameter)
    {
        var type = ResolveParameterType(parameter);
        var parameterAttributes = GetParameterAttributeMetadata(parameter);
        return new SemanticSymbol(
            parameter.Variable.Text,
            SemanticSymbolKind.Parameter,
            type,
            parameter.Variable.Span,
            signature: $"{parameter.Variable.Text}: {type.Name}",
            aliases: GetParameterAliases(parameter),
            isMandatory: parameterAttributes.IsMandatory,
            parameterSets: parameterAttributes.ParameterSets,
            valueFromPipeline: parameterAttributes.ValueFromPipeline,
            valueFromPipelineByPropertyName: parameterAttributes.ValueFromPipelineByPropertyName,
            validations: GetParameterValidations(parameter));
    }

    private ParameterValidationMetadata[] GetParameterValidations(ParameterSyntax parameter)
    {
        var validations = new List<ParameterValidationMetadata>();
        foreach (var attribute in parameter.Attributes)
        {
            var name = attribute.Name.Text;
            ParameterValidationKind? kind = name.EndsWith("Attribute", StringComparison.OrdinalIgnoreCase)
                ? ParseValidationKind(name[..^"Attribute".Length])
                : ParseValidationKind(name);
            if (kind is null) continue;

            var arguments = new List<object?>();
            var constantsValid = true;
            foreach (var argument in attribute.Arguments)
            {
                if (TryGetValidationConstant(argument, out var value))
                {
                    arguments.Add(value);
                }
                else
                {
                    _diagnostics.Report(argument.Span,
                        $"{name} arguments must be constant literal values.");
                    constantsValid = false;
                }
            }
            if (!constantsValid) continue;

            var expected = kind switch
            {
                ParameterValidationKind.NotNull or ParameterValidationKind.NotNullOrEmpty => (0, 0),
                ParameterValidationKind.Range or ParameterValidationKind.Length or
                    ParameterValidationKind.Count => (2, 2),
                ParameterValidationKind.Pattern => (1, 1),
                ParameterValidationKind.Set => (1, int.MaxValue),
                _ => (0, 0),
            };
            if (arguments.Count < expected.Item1 || arguments.Count > expected.Item2)
            {
                _diagnostics.Report(attribute.Span,
                    $"{name} requires " + (expected.Item1 == expected.Item2
                        ? $"{expected.Item1} argument(s)."
                        : "at least one argument."));
                continue;
            }
            if (kind is ParameterValidationKind.Length or ParameterValidationKind.Count &&
                (!TryGetNonNegativeInt(arguments[0], out var minimum) ||
                 !TryGetNonNegativeInt(arguments[1], out var maximum) || minimum > maximum))
            {
                _diagnostics.Report(attribute.Span,
                    $"{name} bounds must be non-negative integers with minimum not greater than maximum.");
                continue;
            }
            if (kind == ParameterValidationKind.Range &&
                (arguments[0] is not IComparable rangeMinimum || arguments[1] is null ||
                 CompareValidationConstants(rangeMinimum, arguments[1]!) > 0))
            {
                _diagnostics.Report(attribute.Span,
                    $"{name} bounds must have minimum not greater than maximum.");
                continue;
            }
            if (kind == ParameterValidationKind.Pattern && arguments[0] is not string)
            {
                _diagnostics.Report(attribute.Span, "ValidatePattern requires a constant string pattern.");
                continue;
            }
            if (kind == ParameterValidationKind.Pattern)
            {
                try
                {
                    _ = new System.Text.RegularExpressions.Regex(
                        (string)arguments[0]!,
                        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                        TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException)
                {
                    _diagnostics.Report(attribute.Span,
                        "ValidatePattern requires a valid regular expression.");
                    continue;
                }
            }
            validations.Add(new ParameterValidationMetadata(kind.Value, arguments.ToArray()));
        }
        return validations.ToArray();
    }

    private static ParameterValidationKind? ParseValidationKind(string name) => name.ToUpperInvariant() switch
    {
        "VALIDATENOTNULL" => ParameterValidationKind.NotNull,
        "VALIDATENOTNULLOREMPTY" => ParameterValidationKind.NotNullOrEmpty,
        "VALIDATERANGE" => ParameterValidationKind.Range,
        "VALIDATESET" => ParameterValidationKind.Set,
        "VALIDATEPATTERN" => ParameterValidationKind.Pattern,
        "VALIDATELENGTH" => ParameterValidationKind.Length,
        "VALIDATECOUNT" => ParameterValidationKind.Count,
        _ => null,
    };

    private static bool TryGetValidationConstant(ExpressionSyntax expression, out object? value)
    {
        if (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            return TryGetValidationConstant(parenthesized.Expression, out value);
        }
        if (expression is LiteralExpressionSyntax literal)
        {
            value = literal.Value;
            return true;
        }
        if (expression is UnaryExpressionSyntax { Operand: LiteralExpressionSyntax { Value: long number } } unary &&
            unary.OperatorToken.Kind is SyntaxKind.PlusToken or SyntaxKind.MinusToken)
        {
            value = unary.OperatorToken.Kind == SyntaxKind.MinusToken ? checked(-number) : number;
            return true;
        }
        value = null;
        return false;
    }

    private static bool TryGetNonNegativeInt(object? value, out int result)
    {
        if (value is long number && number is >= 0 and <= int.MaxValue)
        {
            result = (int)number;
            return true;
        }
        result = 0;
        return false;
    }

    private static int CompareValidationConstants(IComparable left, object right)
    {
        try
        {
            var converted = Convert.ChangeType(
                right, left.GetType(), System.Globalization.CultureInfo.InvariantCulture);
            return left.CompareTo(converted);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidCastException or
            FormatException or OverflowException)
        {
            return 1;
        }
    }

    private string[] GetParameterAliases(ParameterSyntax parameter)
    {
        var aliases = new List<string>();
        foreach (var attribute in parameter.Attributes.Where(attribute =>
            IsAttribute(attribute.Name.Text, "Alias")))
        {
            foreach (var argument in attribute.Arguments)
            {
                if (argument is LiteralExpressionSyntax { Value: string alias } &&
                    NormalizeParameterName(alias) is { Length: > 0 } normalized)
                {
                    aliases.Add(normalized);
                }
                else
                {
                    _diagnostics.Report(argument.Span, "Alias arguments must be non-empty constant strings.");
                }
            }
        }
        return aliases.ToArray();
    }

    private (
        bool IsMandatory,
        bool ValueFromPipeline,
        bool ValueFromPipelineByPropertyName,
        ParameterSetMetadata[] ParameterSets) GetParameterAttributeMetadata(
        ParameterSyntax parameter)
    {
        var commonMandatory = false;
        var commonValueFromPipeline = false;
        var commonValueFromPipelineByPropertyName = false;
        var parameterSets = new List<ParameterSetMetadata>();
        foreach (var attribute in parameter.Attributes.Where(attribute =>
            IsAttribute(attribute.Name.Text, "Parameter")))
        {
            string? parameterSetName = null;
            var mandatory = false;
            var valueFromPipeline = false;
            var valueFromPipelineByPropertyName = false;
            foreach (var argument in attribute.Arguments.OfType<AssignmentExpressionSyntax>())
            {
                var targetName = GetAssignmentTargetName(argument);
                if (string.Equals(targetName, "Mandatory", StringComparison.OrdinalIgnoreCase))
                {
                    if (argument.Expression is LiteralExpressionSyntax { Value: bool value })
                    {
                        mandatory = value;
                    }
                    else
                    {
                        _diagnostics.Report(
                            argument.Expression.Span, "Parameter Mandatory must be a constant Boolean value.");
                    }
                }
                else if (string.Equals(targetName, "ParameterSetName", StringComparison.OrdinalIgnoreCase))
                {
                    if (argument.Expression is LiteralExpressionSyntax { Value: string value } &&
                        value.Trim() is { Length: > 0 } normalized)
                    {
                        parameterSetName = normalized;
                    }
                    else
                    {
                        _diagnostics.Report(
                            argument.Expression.Span,
                            "ParameterSetName must be a non-empty constant string.");
                    }
                }
                else if (string.Equals(targetName, "ValueFromPipeline", StringComparison.OrdinalIgnoreCase))
                {
                    valueFromPipeline = GetBooleanParameterAttributeValue(argument, "ValueFromPipeline");
                }
                else if (string.Equals(
                    targetName, "ValueFromPipelineByPropertyName", StringComparison.OrdinalIgnoreCase))
                {
                    valueFromPipelineByPropertyName = GetBooleanParameterAttributeValue(
                        argument, "ValueFromPipelineByPropertyName");
                }
            }

            if (parameterSetName is null ||
                parameterSetName.Equals("__AllParameterSets", StringComparison.OrdinalIgnoreCase))
            {
                commonMandatory |= mandatory;
                commonValueFromPipeline |= valueFromPipeline;
                commonValueFromPipelineByPropertyName |= valueFromPipelineByPropertyName;
                continue;
            }
            if (parameterSets.Any(set => set.Name.Equals(
                parameterSetName, StringComparison.OrdinalIgnoreCase)))
            {
                _diagnostics.Report(
                    attribute.Span,
                    $"Parameter set '{parameterSetName}' is declared more than once for parameter " +
                    $"'{parameter.Variable.Text}'.");
                continue;
            }
            parameterSets.Add(new ParameterSetMetadata(
                parameterSetName,
                mandatory,
                valueFromPipeline,
                valueFromPipelineByPropertyName));
        }
        return (
            commonMandatory,
            commonValueFromPipeline,
            commonValueFromPipelineByPropertyName,
            parameterSets.ToArray());
    }

    private bool GetBooleanParameterAttributeValue(AssignmentExpressionSyntax argument, string propertyName)
    {
        if (argument.Expression is LiteralExpressionSyntax { Value: bool value }) return value;
        _diagnostics.Report(
            argument.Expression.Span, $"Parameter {propertyName} must be a constant Boolean value.");
        return false;
    }

    private string? GetDefaultParameterSetName(FunctionDeclarationSyntax function)
    {
        string? result = null;
        foreach (var attribute in function.Body.Statements.OfType<AttributeStatementSyntax>()
            .Where(statement => IsAttribute(statement.Attribute.Name.Text, "CmdletBinding")))
        {
            foreach (var argument in attribute.Attribute.Arguments.OfType<AssignmentExpressionSyntax>())
            {
                if (!string.Equals(
                    GetAssignmentTargetName(argument), "DefaultParameterSetName", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (argument.Expression is LiteralExpressionSyntax { Value: string value } &&
                    value.Trim() is { Length: > 0 } normalized)
                {
                    result = normalized;
                }
                else
                {
                    _diagnostics.Report(
                        argument.Expression.Span,
                        "DefaultParameterSetName must be a non-empty constant string.");
                }
            }
        }
        return result;
    }

    private static string? GetAssignmentTargetName(AssignmentExpressionSyntax argument) => argument.Target switch
    {
        NameExpressionSyntax target => target.Identifier.Text,
        LiteralExpressionSyntax { Value: string targetValue } => targetValue,
        CommandExpressionSyntax target => target.Command.Text,
        _ => null,
    };

    private void ValidateParameterAliases(string functionName, IReadOnlyList<ParameterBinding> parameters)
    {
        var names = new Dictionary<string, ParameterBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in parameters)
        {
            names.TryAdd(NormalizeParameterName(parameter.Symbol.Name), parameter);
        }
        foreach (var parameter in parameters)
        {
            foreach (var alias in parameter.Symbol.Aliases)
            {
                if (names.TryAdd(alias, parameter)) continue;
                _diagnostics.Report(
                    parameter.Syntax.Span,
                    $"Parameter alias '{alias}' conflicts with another name or alias in function '{functionName}'.");
            }
        }
    }

    private static bool IsAttribute(string actualName, string expectedName) =>
        actualName.Equals(expectedName, StringComparison.OrdinalIgnoreCase) ||
        actualName.Equals($"{expectedName}Attribute", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeParameterName(string name) => name.TrimStart('$', '-');

    private TypeSymbol ResolveParameterType(ParameterSyntax parameter)
    {
        if (parameter.TypeConstraint is null)
        {
            return TypeSymbol.Any;
        }

        var name = parameter.TypeConstraint.Name.Text;
        var type = TypeSymbol.Lookup(name);
        if (type is not null || resolver is not null && resolver.TryResolveType(name, out type))
        {
            return type;
        }

        _diagnostics.Report(parameter.TypeConstraint.Name.Span, $"Unknown type '{name}'.");
        return TypeSymbol.Error;
    }

    private static string GetParameterSignature(ParameterSyntax parameter) =>
        parameter.TypeConstraint is null
            ? parameter.Variable.Text
            : $"{parameter.Variable.Text}: {parameter.TypeConstraint.Name.Text}";

    private static IReadOnlyList<ParameterSyntax> GetFunctionParameters(FunctionDeclarationSyntax function) =>
        function.Parameters.Count != 0
            ? function.Parameters
            : function.Body.Statements.OfType<ParamBlockSyntax>().FirstOrDefault()?.Parameters ?? [];

    private void BindDeclaration(LetStatementSyntax declaration)
    {
        var initializerType = BindExpression(declaration.Initializer);
        var declaredType = TypeSymbol.Lookup(declaration.Type.Text);
        if (declaredType is null)
        {
            _diagnostics.Report(declaration.Type.Span, $"Unknown type '{declaration.Type.Text}'.");
            declaredType = TypeSymbol.Error;
        }
        else if (!CanAssign(declaredType, initializerType))
        {
            _diagnostics.Report(
                declaration.Initializer.Span,
                $"Cannot assign a value of type '{initializerType.Name}' to '{declaredType.Name}'.");
        }

        var symbol = new SemanticSymbol(
            declaration.Variable.Text,
            SemanticSymbolKind.Variable,
            declaredType,
            declaration.Variable.Span);
        if (_variables.TryGetValue(symbol.Name, out var existing))
        {
            _diagnostics.Report(declaration.Variable.Span, $"Variable '{symbol.Name}' is already declared.");
            symbol = existing.Symbol;
        }
        else
        {
            _variables.Add(symbol.Name, new VariableState(symbol, declaredType));
        }

        Record(declaration, declaredType, symbol);
        Record(declaration.Variable, declaredType, symbol);
        AddOccurrence(
            symbol,
            declaration.Variable.Span,
            declaredType,
            SemanticOccurrenceRole.Declaration);
    }

    private void BindAssignment(AssignmentStatementSyntax assignment)
    {
        var assignedType = BindExpression(assignment.Expression);
        if (assignedType.Name.Equals(TypeSymbol.Any.Name, StringComparison.OrdinalIgnoreCase))
        {
            _shapeObservationCandidates.Add(assignment.Variable.Text);
        }
        if (_variables.TryGetValue(assignment.Variable.Text, out var state))
        {
            if (assignedType != TypeSymbol.Error)
            {
                state.FlowType = GetAssignmentType(
                    assignment.EqualsToken.Kind,
                    state.FlowType,
                    assignedType);
            }
        }
        else
        {
            var flowType = assignedType == TypeSymbol.Error ? TypeSymbol.Any : assignedType;
            var symbol = new SemanticSymbol(
                assignment.Variable.Text,
                SemanticSymbolKind.Variable,
                TypeSymbol.Any,
                assignment.Variable.Span);
            state = new VariableState(symbol, flowType);
            _variables.Add(symbol.Name, state);
        }

        Record(assignment, state.FlowType, state.Symbol);
        Record(assignment.Variable, state.FlowType, state.Symbol);
        AddOccurrence(
            state.Symbol,
            assignment.Variable.Span,
            state.FlowType,
            state.Symbol.DeclarationSpan == assignment.Variable.Span
                ? SemanticOccurrenceRole.Declaration
                : SemanticOccurrenceRole.Write);
    }

    private static TypeSymbol GetAssignmentType(
        SyntaxKind operatorKind,
        TypeSymbol currentType,
        TypeSymbol valueType)
    {
        if (operatorKind != SyntaxKind.PlusEqualsToken || currentType.ElementType is null)
        {
            return valueType;
        }

        var elementType = currentType.ElementType == TypeSymbol.Any
            ? valueType
            : MergeElementTypes([currentType.ElementType, valueType]);
        return new TypeSymbol($"{elementType.Name}[]", typeof(object[]), ElementType: elementType);
    }

    private TypeSymbol BindExpression(ExpressionSyntax expression)
    {
        var type = expression switch
        {
            MissingExpressionSyntax => TypeSymbol.Error,
            LiteralExpressionSyntax literal => BindLiteral(literal),
            VariableExpressionSyntax variable => BindVariable(variable),
            NameExpressionSyntax => TypeSymbol.Any,
            ParenthesizedExpressionSyntax parenthesized => BindExpression(parenthesized.Expression),
            UnaryExpressionSyntax unary => BindUnary(unary),
            BinaryExpressionSyntax binary => BindBinary(binary),
            CommaExpressionSyntax comma => BindComma(comma),
            CommandExpressionSyntax command => BindCommand(command),
            MemberAccessExpressionSyntax member => BindMember(member),
            ArrayExpressionSyntax array => BindArray(array),
            HashtableExpressionSyntax hashtable => BindHashtable(hashtable),
            TypeExpressionSyntax typeExpression => BindTypeExpression(typeExpression),
            CastExpressionSyntax cast => BindCast(cast),
            IndexExpressionSyntax index => BindIndex(index),
            InvocationExpressionSyntax invocation => BindInvocation(invocation),
            StaticMemberAccessExpressionSyntax member => BindStaticMember(member),
            PipelineExpressionSyntax pipeline => BindPipeline(pipeline),
            ScriptBlockExpressionSyntax scriptBlock => BindScriptBlock(scriptBlock),
            AssignmentExpressionSyntax assignment => BindAssignmentExpression(assignment),
            PostfixUnaryExpressionSyntax postfix => BindExpression(postfix.Operand),
            InvocationOperatorExpressionSyntax invocationOperator => BindInvocationOperator(invocationOperator),
            _ => TypeSymbol.Error,
        };
        _types[expression] = type;
        return type;
    }

    private TypeSymbol BindInvocationOperator(InvocationOperatorExpressionSyntax expression)
    {
        _ = BindExpression(expression.Command);
        foreach (var argument in expression.Arguments) _ = BindExpression(argument);
        return TypeSymbol.Any;
    }

    private TypeSymbol BindTypeExpression(TypeExpressionSyntax expression)
    {
        var type = TypeSymbol.Lookup(expression.Name.Text);
        if (type is null && resolver is not null && resolver.TryResolveType(expression.Name.Text, out var resolved))
        {
            type = resolved;
        }
        return type ?? TypeSymbol.Any;
    }

    private TypeSymbol BindCast(CastExpressionSyntax expression)
    {
        _ = BindExpression(expression.Expression);
        return BindExpression(expression.Type);
    }

    private TypeSymbol BindIndex(IndexExpressionSyntax expression)
    {
        var receiver = BindExpression(expression.Expression);
        _ = BindExpression(expression.Index);
        var type = expression.Expression is VariableExpressionSyntax variable &&
            variable.Variable.Text.Equals("$matches", StringComparison.OrdinalIgnoreCase)
                ? TypeSymbol.String
                : receiver.ElementType ?? TypeSymbol.Any;
        if (expression.Expression is VariableExpressionSyntax indexedVariable &&
            indexedVariable.Variable.Text.Equals("$matches", StringComparison.OrdinalIgnoreCase))
        {
            var indexedSymbol = new SemanticSymbol(
                indexedVariable.Variable.Source.GetText(expression.Span),
                SemanticSymbolKind.Variable,
                type,
                expression.Span,
                description: "Text captured by the most recent successful regular-expression match.");
            Record(expression, type, indexedSymbol);
            AddOccurrence(indexedSymbol, expression.Span, type, SemanticOccurrenceRole.Read);
        }
        return type;
    }

    private TypeSymbol BindInvocation(InvocationExpressionSyntax expression)
    {
        if (expression.Expression is MemberAccessExpressionSyntax member)
        {
            _types[member] = BindMember(member, observeProperty: false);
        }
        else
        {
            _ = BindExpression(expression.Expression);
        }
        foreach (var argument in expression.Arguments) _ = BindExpression(argument);
        return TypeSymbol.Any;
    }

    private TypeSymbol BindStaticMember(StaticMemberAccessExpressionSyntax expression)
    {
        _ = BindExpression(expression.Expression);
        return TypeSymbol.Any;
    }

    private TypeSymbol BindPipeline(PipelineExpressionSyntax expression)
    {
        var type = TypeSymbol.Void;
        for (var index = 0; index < expression.Elements.Count; index++)
        {
            var previous = _hasPipelineInput;
            _hasPipelineInput = index != 0;
            try
            {
                type = BindExpression(expression.Elements[index]);
            }
            finally
            {
                _hasPipelineInput = previous;
            }
        }
        return type;
    }

    private TypeSymbol BindScriptBlock(ScriptBlockExpressionSyntax expression)
    {
        var outerVariables = _variables;
        _variables = CloneVariables(outerVariables);
        _scopeDepth++;
        try
        {
            foreach (var statement in expression.Block.Statements) BindStatement(statement);
            return TypeSymbol.Any;
        }
        finally
        {
            _scopeDepth--;
            _variables = outerVariables;
        }
    }

    private TypeSymbol BindAssignmentExpression(AssignmentExpressionSyntax expression)
    {
        var valueType = BindExpression(expression.Expression);
        if (expression.Target is VariableExpressionSyntax variable)
        {
            if (valueType.Name.Equals(TypeSymbol.Any.Name, StringComparison.OrdinalIgnoreCase))
            {
                _shapeObservationCandidates.Add(variable.Variable.Text);
            }

            if (!_variables.TryGetValue(variable.Variable.Text, out var state))
            {
                var symbol = new SemanticSymbol(variable.Variable.Text, SemanticSymbolKind.Variable,
                    TypeSymbol.Any, variable.Variable.Span);
                state = new VariableState(symbol, valueType);
                _variables.Add(symbol.Name, state);
            }
            else if (valueType != TypeSymbol.Error)
            {
                state.FlowType = GetAssignmentType(
                    expression.OperatorToken.Kind,
                    state.FlowType,
                    valueType);
            }
            Record(variable, state.FlowType, state.Symbol);
            Record(variable.Variable, state.FlowType, state.Symbol);
            AddOccurrence(state.Symbol, variable.Variable.Span, state.FlowType, SemanticOccurrenceRole.Write);
        }
        else
        {
            _ = BindExpression(expression.Target);
        }
        return valueType;
    }

    private static TypeSymbol BindLiteral(LiteralExpressionSyntax literal) => literal.Value switch
    {
        bool => TypeSymbol.Bool,
        long => TypeSymbol.Int,
        string => TypeSymbol.String,
        null => TypeSymbol.Null,
        _ => TypeSymbol.Any,
    };

    private TypeSymbol BindVariable(VariableExpressionSyntax variable)
    {
        if (_variables.TryGetValue(variable.Variable.Text, out var state))
        {
            if (state.FlowType == TypeSymbol.Any &&
                _observedVariableShapes.TryGetValue(variable.Variable.Text, out var observedShape))
            {
                state.FlowType = observedShape;
            }

            Record(variable, state.FlowType, state.Symbol);
            Record(variable.Variable, state.FlowType, state.Symbol);
            AddOccurrence(
                state.Symbol,
                variable.Variable.Span,
                state.FlowType,
                SemanticOccurrenceRole.Read);
            return state.FlowType;
        }

        if (resolver is not null && resolver.TryResolveVariable(variable.Variable.Text, out var definition))
        {
            var symbol = CreateSymbol(definition, declarationSpan: null);
            Record(variable, definition.Type, symbol);
            Record(variable.Variable, definition.Type, symbol);
            AddOccurrence(
                symbol,
                variable.Variable.Span,
                definition.Type,
                SemanticOccurrenceRole.Read);
            return definition.Type;
        }

        return TypeSymbol.Any;
    }

    private TypeSymbol BindUnary(UnaryExpressionSyntax unary)
    {
        var operand = BindExpression(unary.Operand);
        if (unary.OperatorToken.Kind == SyntaxKind.NotToken)
        {
            return operand == TypeSymbol.Error ? TypeSymbol.Error : TypeSymbol.Bool;
        }

        if (operand is var type && (type == TypeSymbol.Any || type == TypeSymbol.Error))
        {
            return type;
        }

        if (operand == TypeSymbol.Int &&
            unary.OperatorToken.Kind is SyntaxKind.PlusToken or SyntaxKind.MinusToken)
        {
            return TypeSymbol.Int;
        }

        _diagnostics.Report(
            unary.OperatorToken.Span,
            $"Operator '{unary.OperatorToken.Text}' is not defined for type '{operand.Name}'.");
        return TypeSymbol.Error;
    }

    private TypeSymbol BindBinary(BinaryExpressionSyntax binary)
    {
        var left = BindExpression(binary.Left);
        var right = BindExpression(binary.Right);
        if (left == TypeSymbol.Error || right == TypeSymbol.Error)
        {
            return TypeSymbol.Error;
        }

        if (left == TypeSymbol.Any || right == TypeSymbol.Any)
        {
            return binary.OperatorToken.Kind is
                SyntaxKind.EqualsEqualsToken or SyntaxKind.NotEqualsToken or
                SyntaxKind.LessToken or SyntaxKind.LessOrEqualsToken or
                SyntaxKind.GreaterToken or SyntaxKind.GreaterOrEqualsToken or
                SyntaxKind.MatchToken or SyntaxKind.InToken or SyntaxKind.AndToken or SyntaxKind.OrToken
                    ? TypeSymbol.Bool
                    : TypeSymbol.Any;
        }

        if (binary.OperatorToken.Kind is SyntaxKind.EqualsEqualsToken or SyntaxKind.NotEqualsToken)
        {
            return TypeSymbol.Bool;
        }

        if (binary.OperatorToken.Kind == SyntaxKind.InToken)
        {
            return TypeSymbol.Bool;
        }

        if (binary.OperatorToken.Kind == SyntaxKind.AsToken)
        {
            return TypeSymbol.Any;
        }

        if (binary.OperatorToken.Kind is SyntaxKind.JoinToken or SyntaxKind.FormatToken)
        {
            return TypeSymbol.String;
        }

        if (binary.OperatorToken.Kind == SyntaxKind.RangeToken)
        {
            return TypeSymbol.Any;
        }

        if (binary.OperatorToken.Kind is
            SyntaxKind.LessToken or SyntaxKind.LessOrEqualsToken or
            SyntaxKind.GreaterToken or SyntaxKind.GreaterOrEqualsToken && left == right)
        {
            return TypeSymbol.Bool;
        }

        if (binary.OperatorToken.Kind is SyntaxKind.AndToken or SyntaxKind.OrToken &&
            IsBooleanLike(left) && IsBooleanLike(right))
        {
            return TypeSymbol.Bool;
        }

        if (binary.OperatorToken.Kind == SyntaxKind.MatchToken && left == TypeSymbol.String)
        {
            return TypeSymbol.Bool;
        }

        if (left == TypeSymbol.Int && right == TypeSymbol.Int)
        {
            return TypeSymbol.Int;
        }

        if (left == TypeSymbol.String && right == TypeSymbol.String &&
            binary.OperatorToken.Kind == SyntaxKind.PlusToken)
        {
            return TypeSymbol.String;
        }

        _diagnostics.Report(
            binary.OperatorToken.Span,
            $"Operator '{binary.OperatorToken.Text}' is not defined for '{left.Name}' and '{right.Name}'.");
        return TypeSymbol.Error;
    }

    private TypeSymbol BindComma(CommaExpressionSyntax comma)
    {
        var elementTypes = new TypeSymbol[comma.Elements.Count];
        for (var index = 0; index < elementTypes.Length; index++)
        {
            elementTypes[index] = BindExpression(comma.Elements[index]);
        }
        var elementType = MergeElementTypes(elementTypes);
        return new TypeSymbol($"{elementType.Name}[]", typeof(object[]), ElementType: elementType);
    }

    private TypeSymbol BindCommand(CommandExpressionSyntax command)
    {
        if (_functions.TryGetValue(command.Command.Text, out var functionBinding))
        {
            var function = functionBinding.Symbol;
            BindFunctionArguments(command, functionBinding);
            Record(command, function.Type, function);
            Record(command.Command, function.Type, function);
            AddOccurrence(function, command.Command.Span, function.Type, SemanticOccurrenceRole.Read);
            return function.Type;
        }

        foreach (var argument in command.Arguments)
        {
            _ = BindExpression(argument);
        }

        if (resolver is null || !resolver.TryResolveCommand(
            command.Command.Text,
            command.Arguments.Select(GetArgumentText).ToArray(),
            out var definition))
        {
            return TypeSymbol.Any;
        }

        var symbol = CreateSymbol(definition, declarationSpan: null);
        Record(command, definition.Type, symbol);
        Record(command.Command, definition.Type, symbol);
        AddOccurrence(
            symbol,
            command.Command.Span,
            definition.Type,
            SemanticOccurrenceRole.Read);
        return definition.Type;
    }

    private void BindFunctionArguments(CommandExpressionSyntax command, FunctionBinding function)
    {
        var boundParameters = new HashSet<SemanticSymbol>(ReferenceEqualityComparer.Instance);
        var positionalIndex = 0;
        for (var index = 0; index < command.Arguments.Count; index++)
        {
            var argument = command.Arguments[index];
            if (argument is NameExpressionSyntax name && name.Identifier.Kind == SyntaxKind.ParameterToken)
            {
                var parameterName = name.Identifier.Text[1..];
                var matches = function.Parameters
                    .Where(binding => GetParameterNames(binding.Symbol).Any(candidate =>
                        candidate.StartsWith(parameterName, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                if (matches.Length == 0)
                {
                    _diagnostics.Report(
                        name.Identifier.Span,
                        $"Function '{function.Symbol.Name}' has no parameter named '-{parameterName}'.");
                    continue;
                }

                var exact = matches.Where(binding => GetParameterNames(binding.Symbol).Any(candidate =>
                    candidate.Equals(parameterName, StringComparison.OrdinalIgnoreCase))).ToArray();
                if (exact.Length != 0)
                {
                    matches = exact;
                }

                if (matches.Length != 1)
                {
                    _diagnostics.Report(
                        name.Identifier.Span,
                        $"Parameter name '-{parameterName}' is ambiguous for function '{function.Symbol.Name}'.");
                    continue;
                }

                var match = matches[0];
                Record(name, match.Symbol.Type, match.Symbol);
                Record(name.Identifier, match.Symbol.Type, match.Symbol);
                AddOccurrence(
                    match.Symbol,
                    name.Identifier.Span,
                    match.Symbol.Type,
                    SemanticOccurrenceRole.Argument);
                if (!boundParameters.Add(match.Symbol))
                {
                    _diagnostics.Report(
                        name.Identifier.Span,
                        $"Parameter '{match.Symbol.Name}' is specified more than once.");
                }

                if (match.Symbol.Type != TypeSymbol.Switch)
                {
                    if (index + 1 >= command.Arguments.Count ||
                        command.Arguments[index + 1] is NameExpressionSyntax nextName &&
                        nextName.Identifier.Kind == SyntaxKind.ParameterToken)
                    {
                        _diagnostics.Report(
                            name.Identifier.Span,
                            $"Parameter '{match.Symbol.Name}' requires an argument.");
                    }
                    else
                    {
                        _ = BindExpression(command.Arguments[++index]);
                    }
                }

                continue;
            }

            while (positionalIndex < function.Parameters.Count &&
                boundParameters.Contains(function.Parameters[positionalIndex].Symbol))
            {
                positionalIndex++;
            }

            if (positionalIndex >= function.Parameters.Count)
            {
                _diagnostics.Report(
                    argument.Span,
                    $"Function '{function.Symbol.Name}' received too many positional arguments.");
                _ = BindExpression(argument);
                continue;
            }

            var positional = function.Parameters[positionalIndex++].Symbol;
            boundParameters.Add(positional);
            _ = BindExpression(argument);
            _symbols[argument] = positional;
            AddOccurrence(
                positional,
                argument.Span,
                positional.Type,
                SemanticOccurrenceRole.Argument);
        }

        var parameterSets = function.Parameters.Select(parameter => parameter.Symbol.ParameterSets).ToArray();
        var mandatoryParameters = function.Parameters.Select(parameter => parameter.Symbol.IsMandatory).ToArray();
        var supplied = function.Parameters.Select(parameter => boundParameters.Contains(parameter.Symbol)).ToArray();
        var setNames = ParameterSetResolver.GetSetNames(
            parameterSets, function.Symbol.DefaultParameterSetName);
        var resolution = ParameterSetResolver.Resolve(
            setNames,
            parameterSets,
            mandatoryParameters,
            supplied,
            function.Symbol.DefaultParameterSetName,
            out var selectedSetName);
        var defersToPipelineBinding = _hasPipelineInput && function.Parameters.Any(parameter =>
            AcceptsPipelineInput(parameter.Symbol));
        if (defersToPipelineBinding && resolution != ParameterSetResolution.NoMatch) return;
        if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
        {
            _diagnostics.Report(
                command.Command.Span,
                resolution == ParameterSetResolution.NoMatch
                    ? $"Arguments do not match any parameter set for function '{function.Symbol.Name}'."
                    : $"Parameter set cannot be resolved for function '{function.Symbol.Name}' using the specified arguments.");
            return;
        }

        for (var index = 0; index < function.Parameters.Count; index++)
        {
            if (!ParameterSetResolver.IsMandatory(
                index, selectedSetName, parameterSets, mandatoryParameters) || supplied[index])
            {
                continue;
            }
            var parameter = function.Parameters[index];
            _diagnostics.Report(
                command.Command.Span,
                $"Missing mandatory parameter '{parameter.Symbol.Name}' for function '{function.Symbol.Name}'.");
        }
    }

    private static IEnumerable<string> GetParameterNames(SemanticSymbol parameter)
    {
        yield return NormalizeParameterName(parameter.Name);
        foreach (var alias in parameter.Aliases) yield return alias;
    }

    private static bool AcceptsPipelineInput(SemanticSymbol parameter) =>
        parameter.ValueFromPipeline || parameter.ValueFromPipelineByPropertyName ||
        parameter.ParameterSets.Any(parameterSet =>
            parameterSet.ValueFromPipeline || parameterSet.ValueFromPipelineByPropertyName);

    private TypeSymbol BindMember(MemberAccessExpressionSyntax member) =>
        BindMember(member, observeProperty: true);

    private TypeSymbol BindMember(MemberAccessExpressionSyntax member, bool observeProperty)
    {
        if (observeProperty && member.Expression is VariableExpressionSyntax variable)
        {
            ObserveVariableProperty(variable.Variable.Text, member.Member.Text);
        }

        var receiver = BindExpression(member.Expression);
        var structuralProperty = receiver.Properties?.FirstOrDefault(property =>
            property.Name.Equals(member.Member.Text, StringComparison.OrdinalIgnoreCase));
        SemanticSymbol? symbol = null;
        TypeSymbol result;
        if (structuralProperty is not null)
        {
            result = structuralProperty.Type;
            symbol = new SemanticSymbol(
                structuralProperty.Name,
                SemanticSymbolKind.Property,
                result,
                displayType: result.Name,
                description: $"Duck-typed property{(structuralProperty.IsOptional ? " (optional)" : string.Empty)} inferred from `{receiver.Name}`.",
                module: receiver.Name,
                signature: $"{structuralProperty.Name}{(structuralProperty.IsOptional ? "?" : string.Empty)}: {result.Name}");
        }
        else if (resolver is not null && resolver.TryResolveMember(receiver, member.Member.Text, out var definition))
        {
            result = definition.Type;
            symbol = CreateSymbol(definition, declarationSpan: null);
        }
        else
        {
            result = member.Member.Text.Equals("Count", StringComparison.OrdinalIgnoreCase) ||
                member.Member.Text.Equals("Length", StringComparison.OrdinalIgnoreCase)
                    ? TypeSymbol.Int
                    : TypeSymbol.Any;
        }

        if (symbol is not null)
        {
            Record(member, result, symbol);
            Record(member.Member, result, symbol);
            AddOccurrence(
                symbol,
                TextSpan.FromBounds(member.DotToken.Span.Start, member.Member.Span.End),
                result,
                SemanticOccurrenceRole.Read);
        }

        return result;
    }

    private void ObserveVariableProperty(string variableName, string propertyName)
    {
        if (!_shapeObservationCandidates.Contains(variableName)) return;
        if (!_variables.TryGetValue(variableName, out var state)) return;

        var current = state.FlowType;

        if ((current != TypeSymbol.Any && current.Properties is null) ||
            current.Properties?.Any(property =>
                property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)) == true)
        {
            return;
        }

        var properties = (current.Properties ??
                _observedVariableShapes.GetValueOrDefault(variableName)?.Properties ?? [])
            .ToList();
        if (!properties.Any(property =>
            property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)))
        {
            properties.Add(new TypePropertySymbol(propertyName, TypeSymbol.Any, IsOptional: false));
        }

        var observedShape = CreateStructuralType(properties);
        _observedVariableShapes[variableName] = observedShape;
        if (state.FlowType == TypeSymbol.Any || state.FlowType.Properties is not null)
        {
            state.FlowType = observedShape;
        }
    }

    private TypeSymbol BindArray(ArrayExpressionSyntax array)
    {
        var elementTypes = new TypeSymbol[array.Elements.Count];
        for (var index = 0; index < array.Elements.Count; index++)
        {
            elementTypes[index] = BindExpression(array.Elements[index]);
        }

        var elementType = MergeElementTypes(elementTypes);
        return new TypeSymbol($"{elementType.Name}[]", typeof(object[]), ElementType: elementType);
    }

    private TypeSymbol BindHashtable(HashtableExpressionSyntax hashtable)
    {
        if (hashtable.Entries.Count == 0)
        {
            return TypeSymbol.Hashtable;
        }

        var properties = new TypePropertySymbol[hashtable.Entries.Count];
        for (var index = 0; index < hashtable.Entries.Count; index++)
        {
            var entry = hashtable.Entries[index];
            properties[index] = new TypePropertySymbol(
                DecodeHashtableKey(entry.Key.Text),
                BindExpression(entry.Value),
                IsOptional: false);
        }

        return CreateStructuralType(properties);
    }

    private static TypeSymbol MergeElementTypes(TypeSymbol[] types)
    {
        if (types.Length == 0)
        {
            return TypeSymbol.Any;
        }

        if (types.All(type => type.Properties is not null))
        {
            var names = types
                .SelectMany(type => type.Properties!)
                .Select(property => property.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var properties = new List<TypePropertySymbol>();
            foreach (var name in names)
            {
                var matches = types
                    .Select(type => type.Properties!.FirstOrDefault(property =>
                        property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var present = matches.Where(property => property is not null).ToArray();
                var propertyType = present.Select(property => property!.Type).Distinct().Count() == 1
                    ? present[0]!.Type
                    : TypeSymbol.Any;
                properties.Add(new TypePropertySymbol(name, propertyType, present.Length != types.Length));
            }

            return CreateStructuralType(properties);
        }

        var first = types[0];
        return types.All(type => type == first) ? first : TypeSymbol.Any;
    }

    private static TypeSymbol CreateStructuralType(IReadOnlyList<TypePropertySymbol> properties)
    {
        var members = string.Join("; ", properties.Select(property =>
            $"{property.Name}{(property.IsOptional ? "?" : string.Empty)}: {property.Type.Name}"));
        return new TypeSymbol($"@{{ {members} }}", typeof(object), properties);
    }

    private static string DecodeHashtableKey(string text) =>
        text.Length >= 2 && text[0] is '\'' or '"' ? text[1..^1] : text;

    private static string GetArgumentText(ExpressionSyntax expression) => expression switch
    {
        NameExpressionSyntax name => name.Identifier.Text,
        LiteralExpressionSyntax literal => literal.LiteralToken.Text,
        VariableExpressionSyntax variable => variable.Variable.Text,
        _ => string.Empty,
    };

    private static bool CanAssign(TypeSymbol target, TypeSymbol source) =>
        target == TypeSymbol.Any || target == TypeSymbol.Error || source == TypeSymbol.Any ||
        source == TypeSymbol.Error ||
        target == source || (source == TypeSymbol.Null && !target.ClrType.IsValueType);

    private static bool IsBooleanLike(TypeSymbol type) =>
        type == TypeSymbol.Bool || type == TypeSymbol.Switch;

    private static SemanticSymbol CreateSymbol(
        SemanticSymbolDefinition definition,
        TextSpan? declarationSpan) => new(
            definition.Name,
            definition.Kind,
            definition.Type,
            declarationSpan,
            definition.DisplayType,
            definition.Description,
            definition.Module,
            definition.Signature,
            definition.DescriptionProvider,
            definition.DisplayKind,
            definition.Parameters,
            defaultParameterSetName: definition.DefaultParameterSetName);

    private void Record(SyntaxNode node, TypeSymbol type, SemanticSymbol symbol)
    {
        _types[node] = type;
        _symbols[node] = symbol;
    }

    private void AddOccurrence(
        SemanticSymbol symbol,
        TextSpan span,
        TypeSymbol type,
        SemanticOccurrenceRole role) =>
        _occurrences.Add(new SemanticOccurrence(symbol, span, type, role, _scopeDepth));

    private sealed class VariableState(SemanticSymbol symbol, TypeSymbol flowType)
    {
        public SemanticSymbol Symbol { get; } = symbol;

        public TypeSymbol FlowType { get; set; } = flowType;
    }

    private sealed record ParameterBinding(ParameterSyntax Syntax, SemanticSymbol Symbol);

    private sealed record FunctionBinding(
        FunctionDeclarationSyntax Syntax,
        SemanticSymbol Symbol,
        IReadOnlyList<ParameterBinding> Parameters);
}
