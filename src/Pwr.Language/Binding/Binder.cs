using Pwr.Language.Diagnostics;
using Pwr.Language.Runtime;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Binding;

/// <summary>Transforms recoverable syntax and resolved semantics into bound nodes.</summary>
internal sealed class Binder(SemanticModel semanticModel, EvaluationSession? session = null)
{
    private readonly DiagnosticBag _diagnostics = new();
    private readonly Dictionary<string, SemanticSymbol> _sessionVariables = CreateSessionVariables(session);
    private bool _hasPipelineInput;

    public BoundProgram Bind(IReadOnlyList<StatementSyntax> statements) =>
        new(statements.Select(BindStatement).ToArray(), [.. _diagnostics]);

    private BoundStatement BindStatement(StatementSyntax syntax) => syntax switch
    {
        LetStatementSyntax declaration => new BoundVariableDeclaration(
            GetSymbol(declaration, declaration.Variable, SemanticSymbolKind.Variable),
            BindExpression(declaration.Initializer)),
        AssignmentStatementSyntax assignment => new BoundAssignmentStatement(
            GetSymbol(assignment, assignment.Variable, SemanticSymbolKind.Variable),
            BindExpression(assignment.Expression),
            assignment.EqualsToken.Kind),
        ExpressionStatementSyntax expression => new BoundExpressionStatement(
            BindExpression(expression.Expression),
            SuppressesStatementOutput(expression.Expression)),
        FunctionDeclarationSyntax function => BindFunction(function),
        ReturnStatementSyntax returnStatement => new BoundReturnStatement(
            returnStatement.Expression is null ? null : BindExpression(returnStatement.Expression)),
        IfStatementSyntax ifStatement => new BoundIfStatement(
            ifStatement.Clauses.Select(clause => new BoundConditionalClause(
                BindExpression(clause.Condition), BindBlock(clause.Body))).ToArray(),
            ifStatement.ElseClause is null ? null : BindBlock(ifStatement.ElseClause.Body)),
        WhileStatementSyntax whileStatement => new BoundWhileStatement(
            BindExpression(whileStatement.Condition), BindBlock(whileStatement.Body)),
        ForEachStatementSyntax forEach => new BoundForEachStatement(
            GetSymbol(forEach.Variable, SemanticSymbolKind.Variable),
            BindExpression(forEach.Collection),
            BindBlock(forEach.Body)),
        ForStatementSyntax forStatement => new BoundForStatement(
            BindOptionalExpression(forStatement.Initializer),
            BindOptionalExpression(forStatement.Condition),
            BindOptionalExpression(forStatement.Iterator),
            BindBlock(forStatement.Body)),
        DoStatementSyntax doStatement => new BoundDoStatement(
            BindBlock(doStatement.Body), BindExpression(doStatement.Condition), doStatement.IsUntil),
        SwitchStatementSyntax switchStatement => BindSwitch(switchStatement),
        TryStatementSyntax tryStatement => BindTry(tryStatement),
        ThrowStatementSyntax throwStatement => new BoundThrowStatement(
            BindOptionalExpression(throwStatement.Expression)),
        ExitStatementSyntax exitStatement => new BoundExitStatement(
            BindOptionalExpression(exitStatement.Expression)),
        AttributeStatementSyntax attribute => new BoundAttributeStatement(
            attribute.Attribute.Name.Text,
            attribute.Attribute.Arguments.Select(BindExpression).ToArray()),
        LabeledStatementSyntax labeled => new BoundLabeledStatement(
            labeled.Label.Text, BindStatement(labeled.Statement)),
        BreakStatementSyntax breakStatement => new BoundBreakStatement(breakStatement.Label?.Text),
        ContinueStatementSyntax continueStatement => new BoundContinueStatement(continueStatement.Label?.Text),
        ParamBlockSyntax parameterBlock => BindParameterBlock(parameterBlock),
        UsingStatementSyntax usingStatement => new BoundUsingStatement(
            usingStatement.DirectiveKind?.Text, usingStatement.Name.Text),
        NamedBlockStatementSyntax namedBlock => new BoundNamedBlockStatement(
            namedBlock.Keyword.Text, BindBlock(namedBlock.Body)),
        TrapStatementSyntax trap => new BoundTrapStatement(
            trap.TypeConstraint is null ? null : GetType(trap.TypeConstraint), BindBlock(trap.Body)),
        EnumDeclarationSyntax enumDeclaration => new BoundEnumDeclaration(
            enumDeclaration.Name.Text,
            enumDeclaration.UnderlyingType?.Text,
            enumDeclaration.Members.Select(member => new BoundEnumMember(
                member.Name.Text, member.Value is null ? null : BindExpression(member.Value))).ToArray()),
        GenericStatementSyntax or CompoundStatementSyntax => BindUnsupportedStatement(syntax),
        _ => BindUnsupportedStatement(syntax),
    };

    private BoundFunctionDeclaration BindFunction(FunctionDeclarationSyntax syntax)
    {
        var function = GetSymbol(syntax, syntax.Name, SemanticSymbolKind.Function);
        var parameterSyntax = syntax.Parameters.Count != 0
            ? syntax.Parameters
            : syntax.Body.Statements.OfType<ParamBlockSyntax>().FirstOrDefault()?.Parameters ?? [];
        var parameters = parameterSyntax
            .Select(parameter => GetSymbol(parameter, parameter.Variable, SemanticSymbolKind.Parameter))
            .ToArray();
        var metadata = parameterSyntax.Select((parameter, index) =>
            BindParameterMetadata(parameter, parameters[index])).ToArray();
        return new BoundFunctionDeclaration(function, parameters, BindBlock(syntax.Body), metadata);
    }

    private BoundParameterBlockStatement BindParameterBlock(ParamBlockSyntax syntax)
    {
        var parameters = syntax.Parameters.Select(parameter =>
            GetSymbol(parameter, parameter.Variable, SemanticSymbolKind.Parameter)).ToArray();
        return new BoundParameterBlockStatement(parameters, syntax.Parameters.Select((parameter, index) =>
            BindParameterMetadata(parameter, parameters[index])).ToArray());
    }

    private BoundParameterMetadata BindParameterMetadata(ParameterSyntax syntax, SemanticSymbol symbol) => new(
        symbol,
        syntax.TypeConstraint is null ? null : GetType(syntax.TypeConstraint),
        syntax.Attributes.Select(attribute => new BoundAttributeData(
            attribute.Name.Text, attribute.Arguments.Select(BindExpression).ToArray())).ToArray(),
        syntax.DefaultValue is null ? null : BindExpression(syntax.DefaultValue));

    private BoundBlockStatement BindBlock(BlockStatementSyntax syntax) =>
        new(syntax.Statements.Select(BindStatement).ToArray());

    private BoundSwitchStatement BindSwitch(SwitchStatementSyntax syntax)
    {
        var clauses = syntax.Clauses.Where(clause => clause.Label is not null)
            .Select(clause => new BoundSwitchClause(BindExpression(clause.Label!), BindBlock(clause.Body)))
            .ToArray();
        var defaultBody = syntax.Clauses.FirstOrDefault(clause => clause.DefaultKeyword is not null)?.Body;
        var currentItem = semanticModel.GetSymbolInfo(syntax).Symbol ??
            new SemanticSymbol("$_", SemanticSymbolKind.Variable, TypeSymbol.Any);
        return new BoundSwitchStatement(
            BindExpression(syntax.Condition), currentItem,
            syntax.Parameters.Select(parameter => parameter.Text).ToArray(),
            clauses, defaultBody is null ? null : BindBlock(defaultBody));
    }

    private BoundTryStatement BindTry(TryStatementSyntax syntax) => new(
        BindBlock(syntax.Body),
        syntax.Catches.Select(catchClause => new BoundCatchClause(
            catchClause.Types.Select(type =>
                TypeSymbol.Lookup(type.Name.Text) ?? GetType(type.Name)).ToArray(),
            semanticModel.GetSymbolInfo(catchClause).Symbol ??
                new SemanticSymbol("$_", SemanticSymbolKind.Variable, TypeSymbol.Any),
            BindBlock(catchClause.Body))).ToArray(),
        syntax.FinallyClause is null ? null : BindBlock(syntax.FinallyClause.Body));

    private BoundExpression BindExpression(ExpressionSyntax syntax) => syntax switch
    {
        MissingExpressionSyntax => new BoundErrorExpression(),
        LiteralExpressionSyntax literal => new BoundLiteralExpression(literal.Value, GetType(syntax)),
        VariableExpressionSyntax variable => BindVariable(variable),
        NameExpressionSyntax name => BindName(name),
        ParenthesizedExpressionSyntax parenthesized => BindExpression(parenthesized.Expression),
        UnaryExpressionSyntax unary => new BoundUnaryExpression(
            unary.OperatorToken.Kind, BindExpression(unary.Operand), GetType(syntax)),
        BinaryExpressionSyntax binary => new BoundBinaryExpression(
            BindExpression(binary.Left), binary.OperatorToken.Kind, BindExpression(binary.Right), GetType(syntax)),
        CommaExpressionSyntax comma => new BoundArrayExpression(
            comma.Elements.Select(BindExpression).ToArray(), GetType(comma)),
        CommandExpressionSyntax command => BindCall(command),
        MemberAccessExpressionSyntax member => new BoundMemberAccessExpression(
            BindExpression(member.Expression),
            semanticModel.GetSymbolInfo(member).Symbol ?? semanticModel.GetSymbolInfo(member.Member).Symbol,
            member.Member.Text,
            GetType(member)),
        ArrayExpressionSyntax array => new BoundArrayExpression(
            array.Elements.Select(BindExpression).ToArray(), GetType(array)),
        HashtableExpressionSyntax hashtable => new BoundHashtableExpression(
            hashtable.Entries.Select(entry => new BoundHashtableEntry(entry.Key.Text, BindExpression(entry.Value))).ToArray(),
            GetType(hashtable)),
        AssignmentExpressionSyntax assignment => new BoundAssignmentExpression(
            BindAssignmentTarget(assignment.Target), assignment.OperatorToken.Kind,
            BindExpression(assignment.Expression), GetType(assignment)),
        PostfixUnaryExpressionSyntax postfix => new BoundPostfixUnaryExpression(
            BindExpression(postfix.Operand), postfix.OperatorToken.Kind, GetType(postfix)),
        PipelineExpressionSyntax pipeline => BindPipeline(pipeline),
        ScriptBlockExpressionSyntax scriptBlock => new BoundScriptBlockExpression(
            BindBlock(scriptBlock.Block), GetType(scriptBlock)),
        TypeExpressionSyntax type => new BoundTypeExpression(type.Name.Text, GetType(type)),
        CastExpressionSyntax cast => new BoundCastExpression(BindExpression(cast.Expression), GetType(cast)),
        IndexExpressionSyntax index => new BoundIndexExpression(
            BindExpression(index.Expression), BindExpression(index.Index), GetType(index)),
        InvocationExpressionSyntax invocation => new BoundInvocationExpression(
            BindExpression(invocation.Expression),
            invocation.Arguments.Select(BindExpression).ToArray(), GetType(invocation)),
        StaticMemberAccessExpressionSyntax member => new BoundStaticMemberAccessExpression(
            BindExpression(member.Expression),
            semanticModel.GetSymbolInfo(member).Symbol ?? semanticModel.GetSymbolInfo(member.Member).Symbol,
            member.Member.Text, GetType(member)),
        InvocationOperatorExpressionSyntax invocationOperator => new BoundInvocationOperatorExpression(
            invocationOperator.OperatorToken.Kind, BindCommandArgument(invocationOperator.Command),
            invocationOperator.Arguments.Select(BindCommandArgument).ToArray(), GetType(invocationOperator)),
        _ => BindUnsupportedExpression(syntax),
    };

    private BoundExpression? BindOptionalExpression(ExpressionSyntax? syntax) =>
        syntax is null ? null : BindExpression(syntax);

    private static bool SuppressesStatementOutput(ExpressionSyntax expression) => expression switch
    {
        AssignmentExpressionSyntax => true,
        PostfixUnaryExpressionSyntax => true,
        UnaryExpressionSyntax { OperatorToken.Kind: SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken } => true,
        _ => false,
    };

    private BoundExpression BindAssignmentTarget(ExpressionSyntax syntax) => syntax switch
    {
        NameExpressionSyntax name => new BoundLiteralExpression(name.Identifier.Text, TypeSymbol.String),
        CommandExpressionSyntax { Arguments.Count: 0 } command =>
            new BoundLiteralExpression(command.Command.Text, TypeSymbol.String),
        _ => BindExpression(syntax),
    };

    private BoundExpression BindCommandArgument(ExpressionSyntax syntax) => syntax switch
    {
        NameExpressionSyntax name => new BoundLiteralExpression(name.Identifier.Text, TypeSymbol.String),
        _ => BindExpression(syntax),
    };

    private BoundErrorStatement BindUnsupportedStatement(StatementSyntax syntax)
    {
        _diagnostics.Report(syntax.Span,
            $"Recovered syntax '{syntax.Kind}' has no executable representation.");
        return new BoundErrorStatement();
    }

    private BoundErrorExpression BindUnsupportedExpression(ExpressionSyntax syntax)
    {
        _diagnostics.Report(syntax.Span,
            $"Recovered syntax '{syntax.Kind}' has no executable representation.");
        return new BoundErrorExpression();
    }

    private BoundExpression BindVariable(VariableExpressionSyntax syntax)
    {
        // A command argument's expression node can carry the destination
        // parameter symbol. The variable token still identifies the value to
        // load, so prefer it when producing executable code.
        var symbol = semanticModel.GetSymbolInfo(syntax.Variable).Symbol ??
            semanticModel.GetSymbolInfo(syntax).Symbol;
        if (symbol is null && _sessionVariables.TryGetValue(syntax.Variable.Text, out var sessionSymbol))
        {
            symbol = sessionSymbol;
        }

        return symbol is null ? new BoundErrorExpression() : new BoundVariableExpression(symbol, GetType(syntax));
    }

    private BoundCallExpression BindName(NameExpressionSyntax syntax)
    {
        var symbol = semanticModel.GetSymbolInfo(syntax).Symbol ?? semanticModel.GetSymbolInfo(syntax.Identifier).Symbol;
        if (symbol is not null)
        {
            return new BoundCallExpression(symbol, syntax.Identifier.Text, [], GetType(syntax));
        }

        _diagnostics.Report(syntax.Identifier.Span,
            $"Command '{syntax.Identifier.Text}' could not be resolved.");
        return new BoundCallExpression(null, syntax.Identifier.Text, [], GetType(syntax));
    }

    private BoundCallExpression BindCall(CommandExpressionSyntax syntax)
    {
        var symbol = semanticModel.GetSymbolInfo(syntax).Symbol ?? semanticModel.GetSymbolInfo(syntax.Command).Symbol;
        var arguments = syntax.Arguments.Select(BindCommandArgument).ToArray();
        if (symbol is null)
        {
            _diagnostics.Report(syntax.Command.Span,
                $"Command '{syntax.Command.Text}' could not be resolved.");
        }
        return new BoundCallExpression(
            symbol,
            syntax.Command.Text,
            arguments,
            GetType(syntax),
            BindParameterArguments(syntax, symbol));
    }

    private List<BoundCallArgument> BindParameterArguments(
        CommandExpressionSyntax syntax,
        SemanticSymbol? function)
    {
        if (function is null ||
            function.Kind is not (SemanticSymbolKind.Function or SemanticSymbolKind.Command) ||
            function.Parameters.Count == 0)
        {
            return [];
        }

        var result = new List<BoundCallArgument>();
        var bound = new HashSet<SemanticSymbol>(ReferenceEqualityComparer.Instance);
        var reportBindingDiagnostics = function.Kind == SemanticSymbolKind.Command ||
            function.DeclarationSpan is null;
        var positionalParameters = function.Kind == SemanticSymbolKind.Command
            ? function.Parameters.Where(parameter => parameter.Position is not null)
                .OrderBy(parameter => parameter.Position).ToArray()
            : function.Parameters;
        var positionalIndex = 0;
        for (var index = 0; index < syntax.Arguments.Count; index++)
        {
            var argument = syntax.Arguments[index];
            if (argument is NameExpressionSyntax name && name.Identifier.Kind == SyntaxKind.ParameterToken)
            {
                var parameter = semanticModel.GetSymbolInfo(name).Symbol ??
                    semanticModel.GetSymbolInfo(name.Identifier).Symbol ??
                    ResolveParameter(function, name.Identifier);
                if (parameter is null) continue;
                if (!bound.Add(parameter) && reportBindingDiagnostics)
                {
                    _diagnostics.Report(
                        name.Identifier.Span,
                        $"Parameter '{parameter.Name}' is specified more than once.");
                }
                if (parameter.Type == TypeSymbol.Switch)
                {
                    result.Add(new BoundCallArgument(
                        parameter,
                        new BoundLiteralExpression(true, TypeSymbol.Bool),
                        name.Identifier.Text));
                }
                else if (++index < syntax.Arguments.Count)
                {
                    result.Add(new BoundCallArgument(
                        parameter,
                        BindCommandArgument(syntax.Arguments[index]),
                        name.Identifier.Text));
                }
                else if (reportBindingDiagnostics)
                {
                    _diagnostics.Report(
                        name.Identifier.Span,
                        $"Parameter '{parameter.Name}' requires an argument.");
                }
                continue;
            }

            while (positionalIndex < positionalParameters.Count && bound.Contains(positionalParameters[positionalIndex]))
            {
                positionalIndex++;
            }
            if (positionalIndex >= positionalParameters.Count)
            {
                if (reportBindingDiagnostics)
                {
                    _diagnostics.Report(
                        argument.Span,
                        $"Command '{function.Name}' received too many positional arguments.");
                }
                continue;
            }
            var positional = positionalParameters[positionalIndex++];
            bound.Add(positional);
            result.Add(new BoundCallArgument(positional, BindCommandArgument(argument)));
        }
        if (reportBindingDiagnostics)
        {
            var parameterSets = function.Parameters.Select(parameter => parameter.ParameterSets).ToArray();
            var mandatoryParameters = function.Parameters.Select(parameter => parameter.IsMandatory).ToArray();
            var supplied = function.Parameters.Select(bound.Contains).ToArray();
            var setNames = ParameterSetResolver.GetSetNames(parameterSets, function.DefaultParameterSetName);
            var resolution = ParameterSetResolver.Resolve(
                setNames,
                parameterSets,
                mandatoryParameters,
                supplied,
                function.DefaultParameterSetName,
                out var selectedSetName);
            var defersToPipelineBinding = _hasPipelineInput && function.Parameters.Any(AcceptsPipelineInput);
            if (defersToPipelineBinding && resolution != ParameterSetResolution.NoMatch) return result;
            if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
            {
                _diagnostics.Report(
                    syntax.Command.Span,
                    resolution == ParameterSetResolution.NoMatch
                        ? $"Arguments do not match any parameter set for " +
                            $"{(function.Kind == SemanticSymbolKind.Function ? "function" : "command")} '{function.Name}'."
                        : $"Parameter set cannot be resolved for " +
                            $"{(function.Kind == SemanticSymbolKind.Function ? "function" : "command")} " +
                            $"'{function.Name}' using the specified arguments.");
                return result;
            }
            for (var index = 0; index < function.Parameters.Count; index++)
            {
                if (!ParameterSetResolver.IsMandatory(
                    index, selectedSetName, parameterSets, mandatoryParameters) || supplied[index])
                {
                    continue;
                }
                _diagnostics.Report(
                    syntax.Command.Span,
                    $"Missing mandatory parameter '{function.Parameters[index].Name}' for " +
                    $"{(function.Kind == SemanticSymbolKind.Function ? "function" : "command")} '{function.Name}'.");
            }
        }
        return result;
    }

    private SemanticSymbol? ResolveParameter(SemanticSymbol command, SyntaxToken token)
    {
        var suppliedName = token.Text[1..];
        var matches = command.Parameters.Where(parameter =>
            GetParameterNames(parameter).Any(candidate =>
                candidate.StartsWith(suppliedName, StringComparison.OrdinalIgnoreCase))).ToArray();
        var exact = matches.Where(parameter => GetParameterNames(parameter).Any(candidate =>
            candidate.Equals(suppliedName, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1) matches = exact;
        if (matches.Length == 1) return matches[0];

        var kind = command.Kind == SemanticSymbolKind.Function ? "Function" : "Command";
        _diagnostics.Report(token.Span, matches.Length == 0
            ? $"{kind} '{command.Name}' has no parameter named '-{suppliedName}'."
            : $"Parameter name '-{suppliedName}' is ambiguous for {kind.ToLowerInvariant()} '{command.Name}'.");
        return null;
    }

    private static IEnumerable<string> GetParameterNames(SemanticSymbol parameter)
    {
        yield return parameter.Name.TrimStart('$', '-');
        foreach (var alias in parameter.Aliases) yield return alias;
    }

    private BoundPipelineExpression BindPipeline(PipelineExpressionSyntax pipeline)
    {
        var elements = new BoundExpression[pipeline.Elements.Count];
        for (var index = 0; index < pipeline.Elements.Count; index++)
        {
            var previous = _hasPipelineInput;
            _hasPipelineInput = index != 0;
            try
            {
                elements[index] = BindExpression(pipeline.Elements[index]);
            }
            finally
            {
                _hasPipelineInput = previous;
            }
        }
        return new BoundPipelineExpression(elements, GetType(pipeline));
    }

    private static bool AcceptsPipelineInput(SemanticSymbol parameter) =>
        parameter.ValueFromPipeline || parameter.ValueFromPipelineByPropertyName ||
        parameter.ParameterSets.Any(parameterSet =>
            parameterSet.ValueFromPipeline || parameterSet.ValueFromPipelineByPropertyName);

    private TypeSymbol GetType(SyntaxNode syntax) => semanticModel.GetTypeInfo(syntax).Type;

    private SemanticSymbol GetSymbol(SyntaxNode node, SyntaxToken token, SemanticSymbolKind fallbackKind) =>
        semanticModel.GetDeclaredSymbol(node) ?? semanticModel.GetSymbolInfo(node).Symbol ??
        semanticModel.GetSymbolInfo(token).Symbol ?? GetSymbol(token, fallbackKind);

    private SemanticSymbol GetSymbol(SyntaxToken token, SemanticSymbolKind fallbackKind)
    {
        if (_sessionVariables.TryGetValue(token.Text, out var existing))
        {
            return existing;
        }

        return new SemanticSymbol(token.Text, fallbackKind, GetType(token), token.Span);
    }

    private static Dictionary<string, SemanticSymbol> CreateSessionVariables(EvaluationSession? session) =>
        session?.Variables.ToDictionary(
            pair => pair.Key,
            pair => new SemanticSymbol(pair.Key, SemanticSymbolKind.Variable, pair.Value.Type),
            StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, SemanticSymbol>(StringComparer.OrdinalIgnoreCase);
}
