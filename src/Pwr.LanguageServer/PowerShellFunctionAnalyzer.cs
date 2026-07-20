using System.Text;
using Pwr.Language.Semantics;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

internal static class PowerShellFunctionAnalyzer
{
    public static void AddOccurrences(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        Dictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<string, TypeSymbol> indexedHashtableShapes,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints,
        List<LspDiagnostic> diagnostics)
    {
        AddOccurrencesCore(
            source,
            text,
            parser,
            documentVariables,
            indexedHashtableShapes,
            occurrences,
            inlayHints,
            diagnostics);
    }

    private static void AddOccurrencesCore(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        Dictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<string, TypeSymbol> indexedHashtableShapes,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints,
        List<LspDiagnostic> diagnostics)
    {
        var functions = BuildFunctionModels(text, parser);
        var scriptDefinitions = new Dictionary<string, TextSpan>(StringComparer.OrdinalIgnoreCase);
        var scriptParameterEnd = functions.Count > 0 ? functions[0].HeaderIndex : text.Length;
        foreach (var parameter in ParseParameters(text, parser, 0, scriptParameterEnd))
        {
            documentVariables[parameter.Name] = parameter.Type;
            scriptDefinitions[parameter.Name] = parameter.DeclarationSpan;
        }
        AnalyzeScope(
            source,
            text,
            parser,
            0,
            text.Length,
            documentVariables,
            scriptDefinitions,
            functions,
            new Dictionary<ParameterKey, TypeSymbol>(),
            occurrences,
            inlayHints);

        var callSiteVariables = new Dictionary<string, TypeSymbol>(documentVariables, StringComparer.OrdinalIgnoreCase);
        foreach (var shape in indexedHashtableShapes) callSiteVariables[shape.Key] = shape.Value;
        var inferredParameterTypes = InferParameterTypesFromCallSites(text, parser, callSiteVariables, functions);
        foreach (var function in parser.ParseFunctionHeaders())
        {
            var functionName = text.Substring(function.Name.Start, function.Name.Length);
            var openBrace = function.OpenBrace.Start;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0)
            {
                if (diagnostics.Count == 0)
                {
                    diagnostics.Add(DocumentAnalyzer.CreateAnalyzerDiagnostic(
                        source,
                        "PWR1002",
                        $"The body of function '{functionName}' could not be analyzed. Other language features remain available."));
                }

                continue;
            }

            AnalyzeFunction(
                source,
                text,
                parser,
                function,
                openBrace,
                closeBrace,
                functions,
                inferredParameterTypes,
                documentVariables,
                occurrences,
                inlayHints,
                diagnostics);
        }
    }

    private static void AnalyzeFunction(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        PowerShellFunctionHeader function,
        int openBrace,
        int closeBrace,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferredParameterTypes,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints,
        List<LspDiagnostic> diagnostics)
    {
        var body = text[(openBrace + 1)..closeBrace];
        var bodyOffset = openBrace + 1;
        var variables = new Dictionary<string, TypeSymbol>(StringComparer.OrdinalIgnoreCase);
        var definitions = new Dictionary<string, TextSpan>(StringComparer.OrdinalIgnoreCase);
        var parameterDisplay = new List<string>();
        var parameters = new List<FunctionParameter>();
        var parameterDescriptions = GetParameterDescriptions(text, function.Position, body);

        var functionName = text.Substring(function.Name.Start, function.Name.Length);
        foreach (var parameter in ParseParameters(text, parser, bodyOffset, closeBrace))
        {
            var key = CreateParameterKey(functionName, parameter.Name[1..]);
            variables[parameter.Name] = inferredParameterTypes.GetValueOrDefault(key, parameter.Type);
            definitions[parameter.Name] = parameter.DeclarationSpan;
            parameterDisplay.Add($"{parameter.Name}: {parameter.Type.Name}");
            parameterDescriptions.TryGetValue(parameter.Name[1..], out var description);
            parameters.Add(new FunctionParameter(
                parameter.Name[1..],
                parameter.Type,
                description,
                parameter.DeclarationSpan));
        }
        AnalyzeScope(
            source,
            text,
            parser,
            bodyOffset,
            closeBrace,
            variables,
            definitions,
            functions,
            inferredParameterTypes,
            occurrences,
            inlayHints);

        var functionDeclarationSpan = CreateUtf8Span(text, function.Name.Start, function.Name.Length);
        var returnType = InferReturnType(body, variables, functionName);
        var signature = $"function {functionName}({string.Join(", ", parameterDisplay)}): {returnType.Name}";
        if (returnType != TypeSymbol.Any && returnType != TypeSymbol.Null)
        {
            var hintOffset = Encoding.UTF8.GetByteCount(text.AsSpan(0, function.Name.End));
            var hintPosition = source.GetLspPosition(hintOffset);
            inlayHints.Add(new LspInlayHint(
                new LspPosition(hintPosition.Line, hintPosition.Column),
                $": {returnType.Name}",
                Kind: 1));
        }

        occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
            functionName,
            functionDeclarationSpan,
            returnType.Name,
            "User-defined PowerShell function.",
            "Function",
            "script",
            signature,
            source,
            functionDeclarationSpan));

        AddFunctionCallOccurrences(
            source,
            text,
            parser,
            functionName,
            function.Name.Start,
            returnType,
            signature,
            parameters,
            functionDeclarationSpan,
            occurrences,
            documentVariables,
            diagnostics);
    }

    private static Dictionary<ParameterKey, TypeSymbol> InferParameterTypesFromCallSites(
        string text,
        PowerShellAnalysisParser parser,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyList<FunctionModel> functions)
    {
        var inferred = new Dictionary<ParameterKey, TypeSymbol>();
        var maximumPasses = Math.Max(1, functions.Sum(function => function.Parameters.Count));
        for (var pass = 0; pass < maximumPasses; pass++)
        {
            var changed = false;
            foreach (var function in functions)
            {
                foreach (var parameter in function.Parameters.Where(parameter =>
                    parameter.DeclaredType == TypeSymbol.Hashtable || parameter.DeclaredType == TypeSymbol.Any))
                {
                    var candidates = FindCallArgumentTypes(
                        text,
                        parser,
                        function,
                        parameter,
                        functions,
                        documentVariables,
                        inferred);
                    var merged = MergeStructuralTypes(candidates);
                    var key = CreateParameterKey(function.Name, parameter.Name[1..]);
                    if (merged is not null &&
                        (!inferred.TryGetValue(key, out var current) || current.Name != merged.Name))
                    {
                        inferred[key] = merged;
                        changed = true;
                    }
                }
            }

            if (!changed) break;
        }

        return inferred;
    }

    private static List<FunctionModel> BuildFunctionModels(string text, PowerShellAnalysisParser parser)
    {
        var functions = new List<FunctionModel>();
        foreach (var header in parser.ParseFunctionHeaders())
        {
            var openBrace = header.OpenBrace.Start;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0) continue;

            var parameters = ParseParameters(text, parser, openBrace + 1, closeBrace)
                .Select(parameter => new FunctionModelParameter(parameter.Name, parameter.Type))
                .ToArray();

            functions.Add(new FunctionModel(
                text.Substring(header.Name.Start, header.Name.Length),
                header.Name.Start,
                header.Position,
                openBrace,
                closeBrace,
                parameters));
        }

        return functions;
    }

    private static void AnalyzeScope(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        int start,
        int end,
        Dictionary<string, TypeSymbol> variables,
        Dictionary<string, TextSpan> definitions,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferredParameterTypes,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints)
    {
        var nestedFunctions = functions.Where(function =>
                function.HeaderIndex >= start && function.CloseBrace < end &&
                !functions.Any(parent =>
                    parent.HeaderIndex >= start &&
                    parent.HeaderIndex < function.HeaderIndex &&
                    parent.CloseBrace > function.CloseBrace))
            .OrderBy(function => function.HeaderIndex)
            .ToArray();
        var segmentStart = start;
        foreach (var nestedFunction in nestedFunctions)
        {
            AnalyzeScopeSegment(
                source,
                text,
                parser,
                segmentStart,
                nestedFunction.HeaderIndex,
                variables,
                definitions,
                functions,
                inferredParameterTypes,
                occurrences,
                inlayHints);
            segmentStart = nestedFunction.CloseBrace + 1;
        }

        AnalyzeScopeSegment(
            source,
            text,
            parser,
            segmentStart,
            end,
            variables,
            definitions,
            functions,
            inferredParameterTypes,
            occurrences,
            inlayHints);
    }

    private static void AnalyzeScopeSegment(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        int start,
        int end,
        Dictionary<string, TypeSymbol> variables,
        Dictionary<string, TextSpan> definitions,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferredParameterTypes,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints)
    {
        if (start >= end) return;
        var scopeText = text[start..end];
        var scopeParser = new PowerShellAnalysisParser(scopeText);
        InferScopeAssignments(scopeText, scopeParser, variables);
        AddAssignmentDefinitionsAndHints(
            source,
            text,
            scopeText,
            scopeParser,
            start,
            variables,
            definitions,
            inlayHints);

        foreach (var loop in scopeParser.ParseForeachLoops())
        {
            var loopVariableName = scopeText.Substring(loop.Variable.Start, loop.Variable.Length);
            var collectionName = scopeText.Substring(loop.Collection.Start, loop.Collection.Length);
            var loopIndex = start + loop.Start;
            var collection = loop.EnumeratesKeys
                ? null
                : ResolveCollectionType(
                    text,
                    parser,
                    collectionName,
                    loopIndex,
                    functions,
                    variables,
                    inferredParameterTypes);
            var elementType = collection?.ElementType ?? TypeSymbol.Any;
            variables[loopVariableName] = elementType;
            definitions[loopVariableName] = CreateUtf8Span(
                text,
                start + loop.Variable.Start,
                loop.Variable.Length);

            if (elementType != TypeSymbol.Any && elementType != TypeSymbol.Null)
            {
                var hintOffset = Encoding.UTF8.GetByteCount(
                    text.AsSpan(0, start + loop.Variable.End));
                var hintPosition = source.GetLspPosition(hintOffset);
                var lspHintPosition = new LspPosition(hintPosition.Line, hintPosition.Column);
                inlayHints.RemoveAll(hint => hint.Position == lspHintPosition);
                inlayHints.Add(new LspInlayHint(lspHintPosition, $": {elementType.Name}", Kind: 1));
            }
        }

        AddScopedVariableOccurrences(source, text, start, end, variables, definitions, occurrences);
        AddKnownMembers(source, text, scopeText, scopeParser, start, variables, occurrences);
    }

    private static List<TypeSymbol> FindCallArgumentTypes(
        string text,
        PowerShellAnalysisParser parser,
        FunctionModel target,
        FunctionModelParameter parameter,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        var result = new List<TypeSymbol>();
        foreach (var call in parser.FindWords(target.Name))
        {
            if (call.Start == target.DeclarationIndex) continue;
            var commandEnd = FindCommandEnd(text, call.End);
            var argument = parser.FindNamedVariableArgument(call.End, commandEnd, parameter.Name[1..]);
            if (argument is null) continue;

            var type = ResolveCallArgumentType(
                text,
                parser,
                text.Substring(argument.Value.Start, argument.Value.Length),
                argument.Value.Start,
                functions,
                documentVariables,
                inferred);
            if (type?.Properties is not null) result.Add(type);
        }

        return result;
    }

    private static TypeSymbol? ResolveCallArgumentType(
        string text,
        PowerShellAnalysisParser parser,
        string expression,
        int expressionIndex,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        expression = expression.Trim();
        var expressionParser = new PowerShellAnalysisParser(expression);
        var variableReference = expressionParser.ParseCompleteVariableReference();
        if (variableReference is null) return null;

        var variable = expression.Substring(
            variableReference.Variable.Start,
            variableReference.Variable.Length);
        if (variable.Equals("$_", StringComparison.OrdinalIgnoreCase))
        {
            var pipelineType = ResolvePipelineElementType(
                text, parser, expressionIndex, functions, documentVariables, inferred);
            if (pipelineType is not null) return pipelineType;
        }

        TypeSymbol? type = null;
        if (variableReference.IsIndexed &&
            documentVariables.TryGetValue(variable, out var indexedCollection))
        {
            type = indexedCollection.ElementType;
        }

        type ??= ResolveForeachElementType(
            text, parser, variable, expressionIndex, functions, documentVariables, inferred);

        if (type is null)
        {
            var containingFunction = functions.FirstOrDefault(function =>
                expressionIndex > function.OpenBrace && expressionIndex < function.CloseBrace);
            var forwardedParameter = containingFunction?.Parameters.FirstOrDefault(parameter =>
                parameter.Name.Equals(variable, StringComparison.OrdinalIgnoreCase));
            if (containingFunction is not null && forwardedParameter is not null &&
                inferred.TryGetValue(
                    CreateParameterKey(containingFunction.Name, forwardedParameter.Name[1..]),
                    out var forwardedType))
            {
                type = forwardedType;
            }
        }

        if (type is null && documentVariables.TryGetValue(variable, out var documentType))
        {
            type = documentType;
        }

        foreach (var member in variableReference.Members)
        {
            if (type is null) return null;
            var memberName = expression.Substring(member.Start, member.Length);
            var property = type.Properties?.FirstOrDefault(candidate =>
                candidate.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase));
            if (property is not null)
            {
                type = property.Type;
            }
            else if (DotNetSymbolCatalog.TryGetMember(type, memberName, out var dotNetMember))
            {
                type = dotNetMember.Type;
            }
            else
            {
                return null;
            }
        }

        return type;
    }

    private static TypeSymbol? ResolveForeachElementType(
        string text,
        PowerShellAnalysisParser parser,
        string variable,
        int expressionIndex,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        foreach (var loop in parser.ParseForeachLoops())
        {
            var loopVariable = text.Substring(loop.Variable.Start, loop.Variable.Length);
            if (!loopVariable.Equals(variable, StringComparison.OrdinalIgnoreCase) ||
                loop.Start >= expressionIndex || loop.EnumeratesKeys)
            {
                continue;
            }

            var openBrace = text.IndexOf('{', loop.End);
            if (openBrace < 0 || openBrace >= expressionIndex) continue;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < expressionIndex) continue;

            return ResolveCollectionType(
                text,
                parser,
                text.Substring(loop.Collection.Start, loop.Collection.Length),
                loop.Start,
                functions,
                documentVariables,
                inferred)?.ElementType;
        }

        return null;
    }

    private static TypeSymbol? ResolvePipelineElementType(
        string text,
        PowerShellAnalysisParser parser,
        int expressionIndex,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        foreach (var pipeline in parser.ParsePipelineForEachBlocks())
        {
            if (pipeline.Start >= expressionIndex) continue;
            var openBrace = pipeline.OpenBrace.Start;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < expressionIndex) continue;

            return ResolveCollectionType(
                text,
                parser,
                text.Substring(pipeline.Collection.Start, pipeline.Collection.Length),
                pipeline.Start,
                functions,
                documentVariables,
                inferred)?.ElementType;
        }

        return null;
    }

    private static TypeSymbol? ResolveCollectionType(
        string text,
        PowerShellAnalysisParser parser,
        string variable,
        int position,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        if (documentVariables.TryGetValue(variable, out var collection))
        {
            if (collection.ElementType is not null && !IsUnknownObjectType(collection.ElementType))
            {
                return collection;
            }

            var mutatedElement = InferCollectionMutationElementType(
                text, parser, variable, position, functions, documentVariables, inferred);
            return mutatedElement is null
                ? collection
                : new TypeSymbol(collection.Name, collection.ClrType, ElementType: mutatedElement);
        }

        var inferredElement = InferCollectionMutationElementType(
            text, parser, variable, position, functions, documentVariables, inferred);
        if (inferredElement is not null)
        {
            return new TypeSymbol("object[]", typeof(object[]), ElementType: inferredElement);
        }

        var containingFunction = functions.FirstOrDefault(function =>
            position > function.OpenBrace && position < function.CloseBrace);
        var parameter = containingFunction?.Parameters.FirstOrDefault(candidate =>
            candidate.Name.Equals(variable, StringComparison.OrdinalIgnoreCase));
        return containingFunction is not null && parameter is not null &&
            inferred.TryGetValue(CreateParameterKey(containingFunction.Name, parameter.Name[1..]), out var type)
                ? type
                : null;
    }

    private static TypeSymbol? InferCollectionMutationElementType(
        string text,
        PowerShellAnalysisParser parser,
        string collectionVariable,
        int position,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        var elementTypes = new List<TypeSymbol>();
        foreach (var mutation in parser.ParseCollectionAdditions(collectionVariable))
        {
            if (mutation.Start >= position) continue;
            var properties = new List<TypePropertySymbol>();
            foreach (var entry in parser.ParseHashtableEntries(
                         mutation.ContentStart,
                         mutation.ContentStart + mutation.ContentLength))
            {
                var valueIndex = entry.ValueStart;
                var value = text.Substring(entry.ValueStart, entry.ValueLength);
                var valueType = ResolveCallArgumentType(
                    text, parser, value, valueIndex, functions, documentVariables, inferred) ??
                    InferAssignedExpression(value, documentVariables);
                properties.Add(new TypePropertySymbol(
                    text.Substring(entry.Name.Start, entry.Name.Length),
                    valueType,
                    IsOptional: false));
            }

            if (properties.Count > 0)
            {
                elementTypes.Add(CreateStructuralType(properties));
            }
        }

        return MergeStructuralTypes(elementTypes);
    }

    private static bool IsUnknownObjectType(TypeSymbol type) =>
        type.Properties is null && type.ElementType is null && type.ClrType == typeof(object);

    private static TypeSymbol CreateStructuralType(IReadOnlyList<TypePropertySymbol> properties)
    {
        var members = string.Join("; ", properties.Select(property =>
            $"{property.Name}{(property.IsOptional ? "?" : string.Empty)}: {property.Type.Name}"));
        return new TypeSymbol($"@{{ {members} }}", typeof(object), properties);
    }

    private static TypeSymbol? MergeStructuralTypes(List<TypeSymbol> types)
    {
        if (types.Count == 0) return null;

        var properties = new List<TypePropertySymbol>();
        var names = types.SelectMany(type => type.Properties!).Select(property => property.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var matches = types.Select(type => type.Properties!.FirstOrDefault(property =>
                property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
            var present = matches.Where(property => property is not null).Select(property => property!).ToArray();
            var knownTypes = present.Select(property => property.Type)
                .Where(type => !IsUnknownObjectType(type))
                .Distinct()
                .ToArray();
            var propertyType = knownTypes.Length == 1 ? knownTypes[0] : TypeSymbol.Any;
            properties.Add(new TypePropertySymbol(
                name,
                propertyType,
                present.Length != types.Count || present.Any(property => property.IsOptional)));
        }

        return CreateStructuralType(properties);
    }

    private static ParameterKey CreateParameterKey(string function, string parameter) =>
        new(function.ToLowerInvariant(), parameter.ToLowerInvariant());

    private static void InferScopeAssignments(
        string body,
        PowerShellAnalysisParser parser,
        Dictionary<string, TypeSymbol> variables)
    {
        foreach (var assignment in parser.ParseLineAssignments())
        {
            var name = body.Substring(assignment.Variable.Start, assignment.Variable.Length);
            var type = InferAssignedExpression(
                body.Substring(assignment.ExpressionStart, assignment.ExpressionLength), variables);
            if (type != TypeSymbol.Any &&
                (!variables.TryGetValue(name, out var current) ||
                    current.Properties is null || type.Properties is not null))
            {
                variables[name] = type;
            }
        }
    }

    private static void AddAssignmentDefinitionsAndHints(
        SourceText source,
        string text,
        string body,
        PowerShellAnalysisParser parser,
        int bodyOffset,
        Dictionary<string, TypeSymbol> variables,
        Dictionary<string, TextSpan> definitions,
        List<LspInlayHint> inlayHints)
    {
        foreach (var assignment in parser.ParseLineAssignments())
        {
            var variableName = body.Substring(assignment.Variable.Start, assignment.Variable.Length);
            if (definitions.ContainsKey(variableName) ||
                !variables.TryGetValue(variableName, out var type) ||
                type == TypeSymbol.Any ||
                type == TypeSymbol.Null)
            {
                continue;
            }

            var characterOffset = bodyOffset + assignment.Variable.Start;
            var declarationSpan = CreateUtf8Span(text, characterOffset, assignment.Variable.Length);
            definitions[variableName] = declarationSpan;
            var hintByteOffset = Encoding.UTF8.GetByteCount(
                text.AsSpan(0, characterOffset + assignment.Variable.Length));
            var hintPosition = source.GetLspPosition(hintByteOffset);
            var lspHintPosition = new LspPosition(hintPosition.Line, hintPosition.Column);
            if (!inlayHints.Any(hint => hint.Position == lspHintPosition))
            {
                inlayHints.Add(new LspInlayHint(
                    lspHintPosition,
                    $": {type.Name}",
                    Kind: 1));
            }
        }
    }

    private static TypeSymbol ResolveParameterType(string typeName) =>
        TypeSymbol.Lookup(typeName) ?? DotNetSymbolCatalog.Resolve(typeName) ?? TypeSymbol.Any;

    private static List<ParsedParameter> ParseParameters(
        string text,
        PowerShellAnalysisParser parser,
        int start,
        int end)
    {
        var openParenthesis = FindParamOpenParenthesis(text, start, end);
        if (openParenthesis < 0) return [];
        var closeParenthesis = FindMatchingParenthesis(text, openParenthesis, end);
        if (closeParenthesis < 0) return [];

        var parameters = new List<ParsedParameter>();
        foreach (var parameter in parser.ParseTypedParameters(openParenthesis + 1, closeParenthesis))
        {
            var name = text.Substring(parameter.Variable.Start, parameter.Variable.Length);
            parameters.Add(new ParsedParameter(
                name,
                ResolveParameterType(text.Substring(parameter.TypeStart, parameter.TypeLength)),
                CreateUtf8Span(text, parameter.Variable.Start, parameter.Variable.Length)));
        }

        return parameters;
    }

    private static int FindParamOpenParenthesis(string text, int start, int end)
    {
        var singleQuoted = false;
        var doubleQuoted = false;
        var lineComment = false;
        var blockComment = false;
        for (var index = start; index < end; index++)
        {
            var current = text[index];
            if (lineComment)
            {
                if (current is '\r' or '\n') lineComment = false;
                continue;
            }

            if (blockComment)
            {
                if (current == '#' && index + 1 < end && text[index + 1] == '>')
                {
                    blockComment = false;
                    index++;
                }
                continue;
            }

            if (!singleQuoted && current == '`') { index++; continue; }
            if (!doubleQuoted && current == '\'') { singleQuoted = !singleQuoted; continue; }
            if (!singleQuoted && current == '"') { doubleQuoted = !doubleQuoted; continue; }
            if (singleQuoted || doubleQuoted) continue;
            if (current == '#') { lineComment = true; continue; }
            if (current == '<' && index + 1 < end && text[index + 1] == '#')
            {
                blockComment = true;
                index++;
                continue;
            }

            if (index + 5 > end ||
                !text.AsSpan(index, 5).Equals("param", StringComparison.OrdinalIgnoreCase) ||
                index > start && IsVariablePart(text[index - 1]))
            {
                continue;
            }

            var position = index + 5;
            if (position < end && IsVariablePart(text[position])) continue;
            while (position < end && char.IsWhiteSpace(text[position])) position++;
            if (position < end && text[position] == '(') return position;
        }

        return -1;
    }

    private static int FindMatchingParenthesis(string text, int openParenthesis, int end)
    {
        var depth = 1;
        var singleQuoted = false;
        var doubleQuoted = false;
        var lineComment = false;
        var blockComment = false;
        for (var index = openParenthesis + 1; index < end; index++)
        {
            var current = text[index];
            if (lineComment)
            {
                if (current is '\r' or '\n') lineComment = false;
                continue;
            }

            if (blockComment)
            {
                if (current == '#' && index + 1 < end && text[index + 1] == '>')
                {
                    blockComment = false;
                    index++;
                }
                continue;
            }

            if (!singleQuoted && current == '`') { index++; continue; }
            if (!doubleQuoted && current == '\'') { singleQuoted = !singleQuoted; continue; }
            if (!singleQuoted && current == '"') { doubleQuoted = !doubleQuoted; continue; }
            if (singleQuoted || doubleQuoted) continue;
            if (current == '#') { lineComment = true; continue; }
            if (current == '<' && index + 1 < end && text[index + 1] == '#')
            {
                blockComment = true;
                index++;
                continue;
            }

            if (current == '(') depth++;
            else if (current == ')' && --depth == 0) return index;
        }

        return -1;
    }

    private static Dictionary<string, string> GetParameterDescriptions(
        string text,
        int functionIndex,
        string body)
    {
        var helpText = new List<string>();
        var prefixEnd = functionIndex;
        while (prefixEnd > 0 && char.IsWhiteSpace(text[prefixEnd - 1])) prefixEnd--;
        if (prefixEnd >= 2 && text.AsSpan(prefixEnd - 2, 2).SequenceEqual("#>"))
        {
            var prefixStart = text.LastIndexOf("<#", prefixEnd - 2, StringComparison.Ordinal);
            if (prefixStart >= 0)
            {
                helpText.Add(text[(prefixStart + 2)..(prefixEnd - 2)]);
            }
        }

        var bodyStart = 0;
        while (bodyStart < body.Length && char.IsWhiteSpace(body[bodyStart])) bodyStart++;
        if (body.AsSpan(bodyStart).StartsWith("<#"))
        {
            var close = body.IndexOf("#>", bodyStart + 2, StringComparison.Ordinal);
            if (close >= 0) helpText.Add(body[(bodyStart + 2)..close]);
        }

        var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var help in helpText)
        {
            foreach (var parameterHelp in ParseParameterHelp(help))
            {
                var description = parameterHelp.Description.Trim();
                if (description.Length > 0)
                {
                    descriptions[parameterHelp.Name] = description;
                }
            }
        }

        return descriptions;
    }

    private static IEnumerable<(string Name, string Description)> ParseParameterHelp(string help)
    {
        const string directive = ".PARAMETER";
        for (var lineStart = 0; lineStart < help.Length;)
        {
            var lineEnd = FindLineEnd(help, lineStart);
            var contentStart = lineStart;
            while (contentStart < lineEnd && char.IsWhiteSpace(help[contentStart])) contentStart++;
            var line = help.AsSpan(contentStart, lineEnd - contentStart);
            if (line.StartsWith(directive, StringComparison.OrdinalIgnoreCase) &&
                line.Length > directive.Length && char.IsWhiteSpace(line[directive.Length]))
            {
                var nameSpan = line[directive.Length..].Trim();
                var nameLength = 0;
                while (nameLength < nameSpan.Length &&
                       (nameSpan[nameLength] is '_' or '?' || char.IsLetterOrDigit(nameSpan[nameLength]))) nameLength++;
                if (nameLength > 0)
                {
                    var descriptionStart = SkipLineEnding(help, lineEnd);
                    var descriptionEnd = descriptionStart;
                    var nextLine = descriptionStart;
                    while (nextLine < help.Length)
                    {
                        var nextEnd = FindLineEnd(help, nextLine);
                        var nextContent = nextLine;
                        while (nextContent < nextEnd && char.IsWhiteSpace(help[nextContent])) nextContent++;
                        if (IsHelpDirective(help.AsSpan(nextContent, nextEnd - nextContent))) break;
                        descriptionEnd = nextEnd;
                        nextLine = SkipLineEnding(help, nextEnd);
                        if (nextLine > descriptionEnd) descriptionEnd = nextLine;
                    }

                    yield return (
                        nameSpan[..nameLength].ToString(),
                        help[descriptionStart..Math.Min(descriptionEnd, help.Length)]);
                    lineStart = nextLine;
                    continue;
                }
            }

            lineStart = SkipLineEnding(help, lineEnd);
        }
    }

    private static bool IsHelpDirective(ReadOnlySpan<char> line)
    {
        if (line.Length < 2 || line[0] != '.' || !char.IsAsciiLetterUpper(line[1])) return false;
        var index = 2;
        while (index < line.Length && char.IsAsciiLetterUpper(line[index])) index++;
        return index == line.Length || char.IsWhiteSpace(line[index]);
    }

    private static int FindLineEnd(string text, int start)
    {
        var index = start;
        while (index < text.Length && text[index] is not ('\r' or '\n')) index++;
        return index;
    }

    private static int SkipLineEnding(string text, int index)
    {
        if (index < text.Length && text[index] == '\r') index++;
        if (index < text.Length && text[index] == '\n') index++;
        return index;
    }

    private static void AddScopedVariableOccurrences(
        SourceText source,
        string text,
        int start,
        int end,
        Dictionary<string, TypeSymbol> variables,
        Dictionary<string, TextSpan> definitions,
        List<SymbolOccurrence> occurrences)
    {
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inComment = false;
        for (var position = start; position < end; position++)
        {
            var current = text[position];
            if (inComment)
            {
                if (current is '\r' or '\n') inComment = false;
                continue;
            }

            if (!inDoubleQuote && current == '\'') { inSingleQuote = !inSingleQuote; continue; }
            if (!inSingleQuote && current == '"') { inDoubleQuote = !inDoubleQuote; continue; }
            if (inSingleQuote || inDoubleQuote) continue;
            if (current == '#') { inComment = true; continue; }
            if (current != '$') continue;

            var tokenEnd = position + 1;
            while (tokenEnd < end && IsVariablePart(text[tokenEnd])) tokenEnd++;
            var name = text[position..tokenEnd];
            var occurrenceSpan = CreateUtf8Span(text, position, tokenEnd - position);
            if (TryInferAssignment(text, tokenEnd, end, variables, out var assignedType) &&
                assignedType != TypeSymbol.Any &&
                (!variables.TryGetValue(name, out var currentType) ||
                 currentType.Properties is null ||
                 assignedType.Properties is not null))
            {
                variables[name] = assignedType;
                definitions.TryAdd(name, occurrenceSpan);
            }

            if (definitions.TryGetValue(name, out var definition) &&
                definition.Start <= occurrenceSpan.Start &&
                variables.TryGetValue(name, out var type))
            {
                var startPosition = source.GetLspPosition(occurrenceSpan.Start);
                var endPosition = source.GetLspPosition(occurrenceSpan.End);
                var occurrenceRange = new LspRange(
                    new LspPosition(startPosition.Line, startPosition.Column),
                    new LspPosition(endPosition.Line, endPosition.Column));
                var existing = occurrences.FirstOrDefault(candidate =>
                    candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    candidate.Range == occurrenceRange);
                var inferredMoreSpecificType =
                    (type.Properties is not null || type.ElementType is not null) &&
                    existing is not null &&
                    !existing.TypeName.Equals(type.Name, StringComparison.OrdinalIgnoreCase);
                if (existing is null ||
                    existing.TypeName.Equals("any", StringComparison.OrdinalIgnoreCase) ||
                    inferredMoreSpecificType)
                {
                    if (existing is not null) occurrences.Remove(existing);
                    occurrences.Add(DocumentAnalyzer.CreateOccurrence(
                        name,
                        occurrenceSpan,
                        type.Name,
                        description: null,
                        source,
                        definition));
                }
            }

            position = tokenEnd - 1;
        }
    }

    private static bool TryInferAssignment(
        string text,
        int variableEnd,
        int scopeEnd,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        out TypeSymbol type)
    {
        var position = variableEnd;
        while (position < scopeEnd && text[position] is ' ' or '\t') position++;
        if (position >= scopeEnd || text[position] != '=' ||
            position + 1 < scopeEnd && text[position + 1] == '=')
        {
            type = TypeSymbol.Any;
            return false;
        }

        var expressionStart = position + 1;
        while (expressionStart < scopeEnd && text[expressionStart] is ' ' or '\t') expressionStart++;
        var expressionEnd = expressionStart;
        var quote = '\0';
        var parenthesisDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        for (; expressionEnd < scopeEnd; expressionEnd++)
        {
            var current = text[expressionEnd];
            if (quote != '\0')
            {
                if (current == '`') expressionEnd++;
                else if (current == quote) quote = '\0';
                continue;
            }

            if (current is '\'' or '"') quote = current;
            else if (current == '(') parenthesisDepth++;
            else if (current == ')' && parenthesisDepth > 0) parenthesisDepth--;
            else if (current == '[') bracketDepth++;
            else if (current == ']' && bracketDepth > 0) bracketDepth--;
            else if (current == '{') braceDepth++;
            else if (current == '}' && braceDepth > 0) braceDepth--;
            else if (parenthesisDepth == 0 && bracketDepth == 0 && braceDepth == 0 &&
                     current is '\r' or '\n' or ';' or '}') break;
        }

        type = InferAssignedExpression(text[expressionStart..expressionEnd].Trim(), variables);
        return true;
    }

    private static TypeSymbol InferAssignedExpression(
        string expression,
        IReadOnlyDictionary<string, TypeSymbol> variables)
    {
        if (expression.Length == 0) return TypeSymbol.Any;
        if (expression.StartsWith("[ordered]", StringComparison.OrdinalIgnoreCase) &&
            expression.AsSpan(9).TrimStart().StartsWith("@{")) return TypeSymbol.OrderedDictionary;
        if (expression.StartsWith("@{", StringComparison.Ordinal)) return TypeSymbol.Hashtable;
        if (IsGetChildItemArray(expression, "-File")) return TypeSymbol.FileInfoArray;
        if (IsGetChildItemArray(expression, "-Directory"))
        {
            return new TypeSymbol("DirectoryInfo[]", typeof(DirectoryInfo[]), ElementType: TypeSymbol.DirectoryInfo);
        }
        if (TryParseNewObjectType(expression, out var newObjectType))
        {
            return DotNetSymbolCatalog.Resolve(newObjectType) ?? TypeSymbol.Any;
        }

        var parser = new PowerShellAnalysisParser(expression);
        var staticCall = parser.ParseStaticMemberCalls().FirstOrDefault();
        if (staticCall.HasArguments && staticCall.TypeStart == 1 &&
            expression.AsSpan(staticCall.Member.Start, staticCall.Member.Length).Equals("new", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveParameterType(expression.Substring(staticCall.TypeStart, staticCall.TypeLength));
        }
        if (staticCall.HasArguments)
        {
            var staticReceiver = ResolveParameterType(expression.Substring(staticCall.TypeStart, staticCall.TypeLength));
            var staticMemberName = expression.Substring(staticCall.Member.Start, staticCall.Member.Length);
            if (staticReceiver != TypeSymbol.Any && DotNetSymbolCatalog.TryGetMember(
                staticReceiver,
                staticMemberName,
                out var staticMethod,
                staticOnly: true))
            {
                return staticMethod.Type;
            }
        }
        if (IsMatchesCaptureExpression(expression)) return TypeSymbol.String;
        if (expression[0] is '\'' or '"') return TypeSymbol.String;
        if (expression.Equals("$true", StringComparison.OrdinalIgnoreCase) ||
            expression.Equals("$false", StringComparison.OrdinalIgnoreCase)) return TypeSymbol.Bool;
        if (long.TryParse(expression, out _)) return TypeSymbol.Int;

        var projection = parser.ParseForEachObjectMethodProjection();
        if (projection is not null &&
            variables.TryGetValue(
                expression.Substring(projection.Value.Variable.Start, projection.Value.Variable.Length),
                out var projectionReceiver) &&
            DotNetSymbolCatalog.TryGetMember(
                projectionReceiver,
                expression.Substring(projection.Value.Method.Start, projection.Value.Method.Length),
                out var projectedMember) &&
            projectedMember.Type != TypeSymbol.Void)
        {
            return CreateArrayType(projectedMember.Type);
        }

        var methodCall = parser.ParseLeadingVariableMethodCall();
        if (methodCall is not null &&
            variables.TryGetValue(
                expression.Substring(methodCall.Value.Variable.Start, methodCall.Value.Variable.Length),
                out var receiver) &&
            DotNetSymbolCatalog.TryGetMember(
                receiver,
                expression.Substring(methodCall.Value.Method.Start, methodCall.Value.Method.Length),
                out var method))
        {
            return method.Type;
        }

        var memberChainType = InferVariableMemberChain(expression, variables);
        if (memberChainType is not null) return memberChainType;

        var variable = parser.LeadingVariable();
        return variable is not null && variables.TryGetValue(
            expression.Substring(variable.Value.Start, variable.Value.Length),
            out var variableType)
            ? variableType
            : TypeSymbol.Any;
    }

    private static bool IsGetChildItemArray(string expression, string parameter)
    {
        if (!expression.StartsWith("@(", StringComparison.Ordinal)) return false;
        var content = expression.AsSpan(2).TrimStart();
        if (!content.StartsWith("Get-ChildItem", StringComparison.OrdinalIgnoreCase)) return false;
        var commandEnd = content.IndexOfAny('\r', '\n');
        if (commandEnd >= 0) content = content[..commandEnd];
        var parameterIndex = content.IndexOf(parameter, StringComparison.OrdinalIgnoreCase);
        while (parameterIndex >= 0)
        {
            var end = parameterIndex + parameter.Length;
            if ((parameterIndex == 0 || char.IsWhiteSpace(content[parameterIndex - 1])) &&
                (end == content.Length || char.IsWhiteSpace(content[end]) || content[end] == ')'))
            {
                return true;
            }

            var next = content[(parameterIndex + 1)..].IndexOf(parameter, StringComparison.OrdinalIgnoreCase);
            parameterIndex = next < 0 ? -1 : parameterIndex + 1 + next;
        }

        return false;
    }

    private static bool TryParseNewObjectType(string expression, out string typeName)
    {
        const string command = "New-Object";
        typeName = string.Empty;
        if (!expression.StartsWith(command, StringComparison.OrdinalIgnoreCase) ||
            (expression.Length > command.Length && !char.IsWhiteSpace(expression[command.Length])))
        {
            return false;
        }

        var remaining = expression.AsSpan(command.Length).TrimStart();
        const string typeNameParameter = "-TypeName";
        if (remaining.StartsWith(typeNameParameter, StringComparison.OrdinalIgnoreCase) &&
            remaining.Length > typeNameParameter.Length && char.IsWhiteSpace(remaining[typeNameParameter.Length]))
        {
            remaining = remaining[typeNameParameter.Length..].TrimStart();
        }

        var length = 0;
        while (length < remaining.Length && !char.IsWhiteSpace(remaining[length]) && remaining[length] is not (';' or '|')) length++;
        if (length == 0) return false;
        typeName = remaining[..length].ToString();
        return true;
    }

    private static bool IsMatchesCaptureExpression(string expression)
    {
        const string matches = "$matches";
        if (!expression.StartsWith(matches, StringComparison.OrdinalIgnoreCase)) return false;
        var index = matches.Length;
        while (index < expression.Length && char.IsWhiteSpace(expression[index])) index++;
        if (index >= expression.Length || expression[index++] != '[') return false;
        var close = expression.IndexOf(']', index);
        return close > index && expression.AsSpan(index, close - index).IndexOfAny('\r', '\n') < 0;
    }

    private static TypeSymbol? InferVariableMemberChain(
        string expression,
        IReadOnlyDictionary<string, TypeSymbol> variables)
    {
        var parser = new PowerShellAnalysisParser(expression);
        var chain = parser.ParseCompleteVariableMemberChain();
        if (chain is null ||
            !variables.TryGetValue(
                expression.Substring(chain.Variable.Start, chain.Variable.Length),
                out var receiver))
        {
            return null;
        }

        foreach (var member in chain.Members)
        {
            var memberName = expression.Substring(member.Start, member.Length);
            var structuralProperty = receiver.Properties?.FirstOrDefault(property =>
                property.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase));
            if (structuralProperty is not null)
            {
                receiver = structuralProperty.Type;
            }
            else if (BuiltInMemberCatalog.TryGet(receiver.Name, memberName, out var definition))
            {
                receiver = definition.InferenceType;
            }
            else if (DotNetSymbolCatalog.TryGetMember(receiver, memberName, out var dotNetMember))
            {
                receiver = dotNetMember.Type;
            }
            else
            {
                // The expression is a syntactically valid member chain, but the member is not
                // known. Returning null would make InferAssignedExpression fall back to the
                // leading variable and incorrectly give `$value.Unknown` the type of `$value`.
                return TypeSymbol.Any;
            }
        }

        return receiver;
    }

    private static TypeSymbol CreateArrayType(TypeSymbol elementType)
    {
        if (elementType == TypeSymbol.String) return TypeSymbol.StringArray;
        if (elementType == TypeSymbol.FileInfo) return TypeSymbol.FileInfoArray;

        return new TypeSymbol(
            $"{elementType.Name}[]",
            elementType.ClrType.MakeArrayType(),
            ElementType: elementType);
    }

    private static void AddKnownMembers(
        SourceText source,
        string text,
        string body,
        PowerShellAnalysisParser parser,
        int bodyOffset,
        Dictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences)
    {
        foreach (var chain in parser.ParseVariableMemberChains())
        {
            var variable = body.Substring(chain.Variable.Start, chain.Variable.Length);
            if (!variables.TryGetValue(variable, out var receiver)) continue;

            foreach (var member in chain.Members)
            {
                var name = body.Substring(member.Start, member.Length);
                var structuralProperty = receiver.Properties?.FirstOrDefault(property =>
                    property.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (structuralProperty is not null)
                {
                    var optional = structuralProperty.IsOptional ? " (optional)" : string.Empty;
                    AddMemberOccurrence(
                        $".{name}",
                        structuralProperty.Type.Name,
                        $"Possible duck-typed property{optional} inferred from calls to this function.",
                        "Property",
                        receiver.Name,
                        $"{structuralProperty.Name}{(structuralProperty.IsOptional ? "?" : string.Empty)}: {structuralProperty.Type.Name}",
                        member,
                        bodyOffset,
                        text,
                        source,
                        occurrences);
                    receiver = structuralProperty.Type;
                }
                else if (receiver == TypeSymbol.Hashtable && name.Equals("Keys", StringComparison.OrdinalIgnoreCase))
                {
                    AddMemberOccurrence(".Keys", "ICollection", "Hashtable key collection.", "Property",
                        "hashtable", "Keys: ICollection", member, bodyOffset, text, source, occurrences);
                    break;
                }
                else if (receiver == TypeSymbol.String && name.Equals("Replace", StringComparison.OrdinalIgnoreCase))
                {
                    AddMemberOccurrence(".Replace", "string", "Returns a string with matching text replaced.", "Method",
                        "string", "string Replace(string oldValue, string newValue)", member, bodyOffset, text, source, occurrences);
                    receiver = TypeSymbol.String;
                }
                else if (BuiltInMemberCatalog.TryGet(receiver.Name, name, out var definition))
                {
                    AddMemberOccurrence(
                        $".{name}",
                        definition.DisplayType,
                        definition.Description,
                        "Property",
                        receiver.Name,
                        definition.Signature,
                        member,
                        bodyOffset,
                        text,
                        source,
                        occurrences);
                    receiver = definition.InferenceType;
                }
                else if (DotNetSymbolCatalog.TryGetMember(receiver, name, out var dotNetMember))
                {
                    AddMemberOccurrence(
                        $".{name}",
                        dotNetMember.Type.Name,
                        dotNetMember.Description,
                        dotNetMember.Kind,
                        receiver.Name,
                        dotNetMember.Signature,
                        member,
                        bodyOffset,
                        text,
                        source,
                        occurrences,
                        dotNetMember.DescriptionProvider);
                    receiver = dotNetMember.Type;
                }
                else
                {
                    break;
                }
            }
        }

        AddKnownStaticMembers(source, text, body, parser, bodyOffset, occurrences);
    }

    private static void AddKnownStaticMembers(
        SourceText source,
        string text,
        string body,
        PowerShellAnalysisParser parser,
        int bodyOffset,
        List<SymbolOccurrence> occurrences)
    {
        foreach (var call in parser.ParseStaticMemberCalls())
        {
            var receiver = ResolveParameterType(body.Substring(call.TypeStart, call.TypeLength));
            if (receiver == TypeSymbol.Any || !DotNetSymbolCatalog.TryGetMember(
                receiver,
                body.Substring(call.Member.Start, call.Member.Length),
                out var method,
                staticOnly: true))
            {
                continue;
            }

            var memberName = body.Substring(call.Member.Start, call.Member.Length);
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                $"::{memberName}",
                CreateUtf8Span(text, bodyOffset + call.Member.Start - 2, call.Member.Length + 2),
                method.Type.Name,
                method.Description,
                method.Kind,
                receiver.Name,
                method.Signature,
                source,
                descriptionProvider: method.DescriptionProvider));
        }
    }

    private static void AddMemberOccurrence(
        string name,
        string type,
        string description,
        string kind,
        string module,
        string signature,
        PowerShellAnalysisToken member,
        int offset,
        string text,
        SourceText source,
        List<SymbolOccurrence> occurrences,
        Func<string?>? descriptionProvider = null) => occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
            name,
            CreateUtf8Span(text, offset + member.Start - 1, member.Length + 1),
            type,
            description,
            kind,
            module,
            signature,
            source,
            descriptionProvider: descriptionProvider));

    private static TypeSymbol InferReturnType(
        string body,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        string functionName)
    {
        var outputTypes = new List<TypeSymbol>();
        var parser = new PowerShellAnalysisParser(body);
        foreach (var statement in parser.ParseReturnExpressions())
        {
            var expression = body.Substring(statement.Start, statement.Length).Trim();
            if (expression.Length == 0)
            {
                continue;
            }

            outputTypes.Add(InferReturnedExpression(expression, variables));
        }

        foreach (var match in parser.ParseStatementSegments())
        {
            var statement = body.Substring(match.Start, match.Length).Trim();
            var implicitOutput = InferImplicitOutput(statement, functionName, variables);
            if (implicitOutput is not null)
            {
                outputTypes.Add(implicitOutput);
            }
        }

        return outputTypes.Count switch
        {
            0 => TypeSymbol.Void,
            _ when outputTypes.All(type => type == outputTypes[0]) => outputTypes[0],
            _ => TypeSymbol.Any,
        };
    }

    private static TypeSymbol InferReturnedExpression(
        string expression,
        IReadOnlyDictionary<string, TypeSymbol> variables)
    {
        var memberChainType = InferVariableMemberChain(expression, variables);
        if (memberChainType is not null) return memberChainType;

        if (IsMatchesCaptureExpression(expression))
        {
            return TypeSymbol.String;
        }

        var parser = new PowerShellAnalysisParser(expression);
        var variable = parser.LeadingVariable();
        if (variable is not null && variables.TryGetValue(
            expression.Substring(variable.Value.Start, variable.Value.Length), out var type))
        {
            return type;
        }

        if (expression[0] is '\'' or '"') return TypeSymbol.String;
        if (expression.Equals("$true", StringComparison.OrdinalIgnoreCase) ||
            expression.Equals("$false", StringComparison.OrdinalIgnoreCase)) return TypeSymbol.Bool;
        return long.TryParse(expression, out _) ? TypeSymbol.Int : TypeSymbol.Any;
    }

    private static TypeSymbol? InferImplicitOutput(
        string statement,
        string functionName,
        IReadOnlyDictionary<string, TypeSymbol> variables)
    {
        if (statement.Length == 0 || statement[0] is ')' or ']') return null;
        if (statement.StartsWith("[void]", StringComparison.OrdinalIgnoreCase)) return null;
        if (statement[0] == '$')
        {
            if (LooksLikeAssignment(statement)) return null;
            var parser = new PowerShellAnalysisParser(statement);
            var methodCall = parser.ParseLeadingVariableMethodCall();
            if (methodCall is not null &&
                variables.TryGetValue(
                    statement.Substring(methodCall.Value.Variable.Start, methodCall.Value.Variable.Length),
                    out var methodReceiver) &&
                DotNetSymbolCatalog.TryGetMember(
                    methodReceiver,
                    statement.Substring(methodCall.Value.Method.Start, methodCall.Value.Method.Length),
                    out var method))
            {
                return method.Type == TypeSymbol.Void ? null : method.Type;
            }

            var memberChainType = InferVariableMemberChain(statement, variables);
            if (memberChainType is not null) return memberChainType;
            var member = parser.ParseVariableMemberChains().FirstOrDefault();
            if (member is not null && variables.TryGetValue(
                    statement.Substring(member.Variable.Start, member.Variable.Length), out var receiver) &&
                BuiltInMemberCatalog.TryGet(
                    receiver.Name,
                    statement.Substring(member.Members[0].Start, member.Members[0].Length),
                    out var memberDefinition))
            {
                return memberDefinition.InferenceType;
            }

            var variable = parser.LeadingVariable();
            return variable is not null && variables.TryGetValue(
                    statement.Substring(variable.Value.Start, variable.Value.Length), out var type)
                ? type
                : TypeSymbol.Any;
        }

        var commandParser = new PowerShellAnalysisParser(statement);
        var command = commandParser.LeadingWord();
        if (command is null) return TypeSymbol.Any;

        var name = statement.Substring(command.Value.Start, command.Value.Length);
        if (NonOutputStatementKeywords.Contains(name, StringComparer.OrdinalIgnoreCase) ||
            name.Equals(functionName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return BuiltInCommandCatalog.TryGet(name, out var definition)
            ? definition.InferenceType == TypeSymbol.Null ? null : definition.InferenceType
            : TypeSymbol.Any;
    }

    private static bool LooksLikeAssignment(string statement)
    {
        for (var index = 1; index < statement.Length; index++)
        {
            if (statement[index] != '=') continue;
            var previous = statement[index - 1];
            var next = index + 1 < statement.Length ? statement[index + 1] : '\0';
            return previous is not '-' and not '!' and not '<' and not '>' && next != '=';
        }

        return false;
    }

    private static readonly string[] NonOutputStatementKeywords =
    [
        "break", "catch", "continue", "do", "else", "elseif", "exit", "finally", "for", "foreach",
        "if", "param", "return", "switch", "throw", "trap", "try", "until", "while",
    ];

    private static void AddFunctionCallOccurrences(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        string name,
        int declarationIndex,
        TypeSymbol returnType,
        string signature,
        IReadOnlyList<FunctionParameter> parameters,
        TextSpan declarationSpan,
        List<SymbolOccurrence> occurrences,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<LspDiagnostic> diagnostics)
    {
        foreach (var call in parser.FindWords(name))
        {
            if (call.Start == declarationIndex) continue;
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                name,
                CreateUtf8Span(text, call.Start, call.Length),
                returnType.Name,
                "Call to a user-defined PowerShell function.",
                "Function",
                "script",
                signature,
                source,
                declarationSpan));
            AddFunctionParameterOccurrences(source, text, parser, call, name, parameters, occurrences);
            AddFunctionArgumentDiagnostics(source, text, call, name, parameters, variables, diagnostics);
        }
    }

    private static void AddFunctionArgumentDiagnostics(
        SourceText source,
        string text,
        PowerShellAnalysisToken call,
        string functionName,
        IReadOnlyList<FunctionParameter> parameters,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<LspDiagnostic> diagnostics)
    {
        var commandEnd = FindCommandEnd(text, call.End);
        var arguments = ParseArgumentExpressions(text, call.End, commandEnd);
        var boundParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionalIndex = 0;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            var argumentText = text.Substring(argument.Start, argument.Length);
            FunctionParameter? parameter;
            if (argumentText.StartsWith('-') && argumentText.Length > 1)
            {
                parameter = parameters.FirstOrDefault(candidate =>
                    candidate.Name.Equals(argumentText[1..], StringComparison.OrdinalIgnoreCase));
                if (parameter is null) continue;
                boundParameters.Add(parameter.Name);
                if (parameter.Type == TypeSymbol.Switch) continue;
                if (++index >= arguments.Count) continue;
                argument = arguments[index];
            }
            else
            {
                while (positionalIndex < parameters.Count &&
                    boundParameters.Contains(parameters[positionalIndex].Name)) positionalIndex++;
                if (positionalIndex >= parameters.Count) continue;
                parameter = parameters[positionalIndex++];
                boundParameters.Add(parameter.Name);
            }

            var expression = text.Substring(argument.Start, argument.Length);
            var actualType = InferAssignedExpression(expression, variables);
            if (IsArgumentCompatible(parameter.Type, actualType))
            {
                continue;
            }

            var span = CreateUtf8Span(text, argument.Start, argument.Length);
            var start = source.GetLspPosition(span.Start);
            var end = source.GetLspPosition(span.End);
            diagnostics.Add(new LspDiagnostic(
                new LspRange(
                    new LspPosition(start.Line, start.Column),
                    new LspPosition(end.Line, end.Column)),
                Severity: 1,
                Source: "pwr",
                Code: "PWR1004",
                Message: $"Argument for parameter '-{parameter.Name}' of function '{functionName}' has type " +
                    $"'{actualType.Name}', but '{parameter.Type.Name}' is required."));
        }
    }

    private static List<PowerShellTextRange> ParseArgumentExpressions(string text, int start, int end)
    {
        var result = new List<PowerShellTextRange>();
        var quote = '\0';
        var depth = 0;
        var expressionStart = -1;
        for (var index = start; index <= end; index++)
        {
            var atEnd = index == end;
            var current = atEnd ? ' ' : text[index];
            if (quote != '\0')
            {
                if (current == quote) quote = '\0';
                else if (current == '`' && quote == '"') index++;
                continue;
            }

            if (depth == 0 && char.IsWhiteSpace(current))
            {
                if (expressionStart >= 0)
                {
                    result.Add(new PowerShellTextRange(expressionStart, index - expressionStart));
                    expressionStart = -1;
                }
                continue;
            }

            if (expressionStart < 0) expressionStart = index;
            if (current is '\'' or '"') quote = current;
            else if (current is '(' or '[' or '{') depth++;
            else if (current is ')' or ']' or '}') depth--;
        }

        return result;
    }

    private static bool IsArgumentCompatible(TypeSymbol expected, TypeSymbol actual)
    {
        if (expected == TypeSymbol.Any ||
            actual == TypeSymbol.Any || actual == TypeSymbol.Error || actual == TypeSymbol.Null)
        {
            return true;
        }

        if (expected == actual || expected.ClrType.IsAssignableFrom(actual.ClrType)) return true;
        if (expected == TypeSymbol.Hashtable && actual.Properties is not null) return true;
        if (expected == TypeSymbol.Double && actual == TypeSymbol.Int) return true;
        return expected.ElementType is not null && actual.ElementType is not null &&
            IsArgumentCompatible(expected.ElementType, actual.ElementType);
    }

    private static void AddFunctionParameterOccurrences(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        PowerShellAnalysisToken call,
        string functionName,
        IReadOnlyList<FunctionParameter> parameters,
        List<SymbolOccurrence> occurrences)
    {
        if (parameters.Count == 0) return;

        var commandEnd = FindCommandEnd(text, call.End);
        foreach (var argument in parser.ParseNamedArguments(call.End, commandEnd))
        {
            var argumentName = text.Substring(argument.Name.Start, argument.Name.Length);
            var parameter = parameters.FirstOrDefault(candidate =>
                candidate.Name.Equals(argumentName, StringComparison.OrdinalIgnoreCase));
            if (parameter is null) continue;

            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                $"-{parameter.Name}",
                CreateUtf8Span(text, argument.Start, argument.Length),
                parameter.Type.Name,
                parameter.Description,
                "Parameter",
                functionName,
                $"-{parameter.Name} <{parameter.Type.Name}>",
                source,
                parameter.DeclarationSpan));
        }
    }

    private static int FindCommandEnd(string text, int start)
    {
        var parenthesisDepth = 0;
        var singleQuoted = false;
        var doubleQuoted = false;
        for (var index = start; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '`' && !singleQuoted)
            {
                index++;
                continue;
            }

            if (!doubleQuoted && current == '\'') { singleQuoted = !singleQuoted; continue; }
            if (!singleQuoted && current == '"') { doubleQuoted = !doubleQuoted; continue; }
            if (singleQuoted || doubleQuoted) continue;
            if (current == '(') parenthesisDepth++;
            else if (current == ')' && parenthesisDepth > 0) parenthesisDepth--;
            else if (parenthesisDepth == 0 && current is '\r' or '\n' or ';' or '|' or '}') return index;
        }

        return text.Length;
    }

    private static int FindMatchingBrace(string text, int openBrace)
    {
        var depth = 1;
        var singleQuoted = false;
        var doubleQuoted = false;
        var lineComment = false;
        var blockComment = false;
        for (var index = openBrace + 1; index < text.Length; index++)
        {
            var current = text[index];

            if (lineComment)
            {
                if (current is '\r' or '\n') lineComment = false;
                continue;
            }

            if (blockComment)
            {
                if (current == '#' && index + 1 < text.Length && text[index + 1] == '>')
                {
                    blockComment = false;
                    index++;
                }

                continue;
            }

            if (!singleQuoted && current == '`')
            {
                index++;
                continue;
            }

            if (!doubleQuoted && current == '\'')
            {
                if (singleQuoted && index + 1 < text.Length && text[index + 1] == '\'')
                {
                    index++;
                }
                else
                {
                    singleQuoted = !singleQuoted;
                }

                continue;
            }

            if (!singleQuoted && current == '"')
            {
                doubleQuoted = !doubleQuoted;
                continue;
            }

            if (singleQuoted || doubleQuoted) continue;
            if (current == '#') { lineComment = true; continue; }
            if (current == '<' && index + 1 < text.Length && text[index + 1] == '#')
            {
                blockComment = true;
                index++;
                continue;
            }

            if (current == '{') depth++;
            else if (current == '}' && --depth == 0) return index;
        }

        return -1;
    }

    private static bool IsVariablePart(char value) => value is '_' or '?' || char.IsLetterOrDigit(value);

    private static TextSpan CreateUtf8Span(string text, int start, int length)
    {
        var byteStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, start));
        var byteLength = Encoding.UTF8.GetByteCount(text.AsSpan(start, length));
        return new TextSpan(byteStart, byteLength);
    }

    private sealed record FunctionParameter(
        string Name,
        TypeSymbol Type,
        string? Description,
        TextSpan DeclarationSpan);

    private sealed record ParsedParameter(string Name, TypeSymbol Type, TextSpan DeclarationSpan);

    private readonly record struct ParameterKey(string Function, string Parameter);

    private sealed record FunctionModel(
        string Name,
        int DeclarationIndex,
        int HeaderIndex,
        int OpenBrace,
        int CloseBrace,
        IReadOnlyList<FunctionModelParameter> Parameters);

    private sealed record FunctionModelParameter(string Name, TypeSymbol DeclaredType);

}
