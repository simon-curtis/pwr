using System.Text.RegularExpressions;
using System.Text;
using Pwr.Language.Semantics;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

internal static partial class PowerShellFunctionAnalyzer
{
    public static void AddOccurrences(
        SourceText source,
        Dictionary<string, TypeSymbol> documentVariables,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints,
        List<LspDiagnostic> diagnostics)
    {
        try
        {
            AddOccurrencesCore(source, documentVariables, occurrences, inlayHints, diagnostics);
        }
        catch (RegexMatchTimeoutException)
        {
            diagnostics.Add(DocumentAnalyzer.CreateAnalyzerDiagnostic(
                source,
                "PWR1001",
                "PowerShell function analysis exceeded its time limit. Language features outside the affected analysis remain available."));
        }
    }

    private static void AddOccurrencesCore(
        SourceText source,
        Dictionary<string, TypeSymbol> documentVariables,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints,
        List<LspDiagnostic> diagnostics)
    {
        var text = source.GetText(new TextSpan(0, source.Length));
        var functions = BuildFunctionModels(text);
        var scriptDefinitions = new Dictionary<string, TextSpan>(StringComparer.OrdinalIgnoreCase);
        var scriptParameterEnd = functions.Count > 0 ? functions[0].HeaderIndex : text.Length;
        foreach (var parameter in ParseParameters(text, 0, scriptParameterEnd))
        {
            documentVariables[parameter.Name] = parameter.Type;
            scriptDefinitions[parameter.Name] = parameter.DeclarationSpan;
        }
        AnalyzeScope(
            source,
            text,
            0,
            text.Length,
            documentVariables,
            scriptDefinitions,
            functions,
            new Dictionary<ParameterKey, TypeSymbol>(),
            occurrences,
            inlayHints);

        var inferredParameterTypes = InferParameterTypesFromCallSites(text, documentVariables, functions);
        foreach (Match function in FunctionHeaderRegex().Matches(text))
        {
            var openBrace = function.Index + function.Length - 1;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0)
            {
                if (diagnostics.Count == 0)
                {
                    diagnostics.Add(DocumentAnalyzer.CreateAnalyzerDiagnostic(
                        source,
                        "PWR1002",
                        $"The body of function '{function.Groups[1].Value}' could not be analyzed. Other language features remain available."));
                }

                continue;
            }

            AnalyzeFunction(
                source,
                text,
                function,
                openBrace,
                closeBrace,
                functions,
                inferredParameterTypes,
                occurrences,
                inlayHints);
        }
    }

    private static void AnalyzeFunction(
        SourceText source,
        string text,
        Match function,
        int openBrace,
        int closeBrace,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferredParameterTypes,
        List<SymbolOccurrence> occurrences,
        List<LspInlayHint> inlayHints)
    {
        var body = text[(openBrace + 1)..closeBrace];
        var bodyOffset = openBrace + 1;
        var variables = new Dictionary<string, TypeSymbol>(StringComparer.OrdinalIgnoreCase);
        var definitions = new Dictionary<string, TextSpan>(StringComparer.OrdinalIgnoreCase);
        var parameterDisplay = new List<string>();
        var parameters = new List<FunctionParameter>();
        var parameterDescriptions = GetParameterDescriptions(text, function.Index, body);

        foreach (var parameter in ParseParameters(text, bodyOffset, closeBrace))
        {
            var key = CreateParameterKey(function.Groups[1].Value, parameter.Name[1..]);
            variables[parameter.Name] = inferredParameterTypes.GetValueOrDefault(key, parameter.Type);
            definitions[parameter.Name] = parameter.DeclarationSpan;
            parameterDisplay.Add($"[{parameter.Type.Name}]{parameter.Name}");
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
            bodyOffset,
            closeBrace,
            variables,
            definitions,
            functions,
            inferredParameterTypes,
            occurrences,
            inlayHints);

        var functionName = function.Groups[1];
        var functionDeclarationSpan = CreateUtf8Span(text, functionName.Index, functionName.Length);
        var returnType = InferReturnType(body, variables, functionName.Value);
        var signature = $"function {functionName.Value}({string.Join(", ", parameterDisplay)}): {returnType.Name}";
        if (returnType != TypeSymbol.Any && returnType != TypeSymbol.Null)
        {
            var hintOffset = Encoding.UTF8.GetByteCount(text.AsSpan(0, functionName.Index + functionName.Length));
            var hintPosition = source.GetLspPosition(hintOffset);
            inlayHints.Add(new LspInlayHint(
                new LspPosition(hintPosition.Line, hintPosition.Column),
                $": {returnType.Name}",
                Kind: 1));
        }

        occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
            functionName.Value,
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
            functionName.Value,
            functionName.Index,
            returnType,
            signature,
            parameters,
            functionDeclarationSpan,
            occurrences);
    }

    private static Dictionary<ParameterKey, TypeSymbol> InferParameterTypesFromCallSites(
        string text,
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

    private static List<FunctionModel> BuildFunctionModels(string text)
    {
        var functions = new List<FunctionModel>();
        foreach (Match header in FunctionHeaderRegex().Matches(text))
        {
            var openBrace = header.Index + header.Length - 1;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0) continue;

            var parameters = ParseParameters(text, openBrace + 1, closeBrace)
                .Select(parameter => new FunctionModelParameter(parameter.Name, parameter.Type))
                .ToArray();

            functions.Add(new FunctionModel(
                header.Groups[1].Value,
                header.Groups[1].Index,
                header.Index,
                openBrace,
                closeBrace,
                parameters));
        }

        return functions;
    }

    private static void AnalyzeScope(
        SourceText source,
        string text,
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
        InferScopeAssignments(scopeText, variables);
        AddAssignmentDefinitionsAndHints(
            source,
            text,
            scopeText,
            start,
            variables,
            definitions,
            inlayHints);

        foreach (Match loop in ForeachVariableRegex().Matches(scopeText))
        {
            var loopVariable = loop.Groups[1];
            var loopIndex = start + loop.Index;
            var collection = loop.Groups[3].Success
                ? null
                : ResolveCollectionType(
                    text,
                    loop.Groups[2].Value,
                    loopIndex,
                    functions,
                    variables,
                    inferredParameterTypes);
            var elementType = collection?.ElementType ?? TypeSymbol.Any;
            variables[loopVariable.Value] = elementType;
            definitions[loopVariable.Value] = CreateUtf8Span(
                text,
                start + loopVariable.Index,
                loopVariable.Length);

            if (elementType != TypeSymbol.Any && elementType != TypeSymbol.Null)
            {
                var hintOffset = Encoding.UTF8.GetByteCount(
                    text.AsSpan(0, start + loopVariable.Index + loopVariable.Length));
                var hintPosition = source.GetLspPosition(hintOffset);
                var lspHintPosition = new LspPosition(hintPosition.Line, hintPosition.Column);
                inlayHints.RemoveAll(hint => hint.Position == lspHintPosition);
                inlayHints.Add(new LspInlayHint(lspHintPosition, $": {elementType.Name}", Kind: 1));
            }
        }

        AddScopedVariableOccurrences(source, text, start, end, variables, definitions, occurrences);
        AddKnownMembers(source, text, scopeText, start, variables, occurrences);
    }

    private static List<TypeSymbol> FindCallArgumentTypes(
        string text,
        FunctionModel target,
        FunctionModelParameter parameter,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        var result = new List<TypeSymbol>();
        foreach (Match call in Regex.Matches(
            text,
            $@"(?im)(?<![\w-]){Regex.Escape(target.Name)}(?![\w-])",
            RegexOptions.None,
            TimeSpan.FromMilliseconds(100)))
        {
            if (call.Index == target.DeclarationIndex) continue;
            var commandEnd = FindCommandEnd(text, call.Index + call.Length);
            var arguments = text[(call.Index + call.Length)..commandEnd];
            var argument = Regex.Match(
                arguments,
                $@"(?i)(?<![\w-])-{Regex.Escape(parameter.Name[1..])}(?![\w-])\s+(\$[\w?]+(?:\s*\[[^\]\r\n]+\])?(?:\s*\.\s*[\w]+)*)",
                RegexOptions.None,
                TimeSpan.FromMilliseconds(100));
            if (!argument.Success) continue;

            var argumentIndex = call.Index + call.Length + argument.Groups[1].Index;
            var type = ResolveCallArgumentType(
                text,
                argument.Groups[1].Value,
                argumentIndex,
                functions,
                documentVariables,
                inferred);
            if (type?.Properties is not null) result.Add(type);
        }

        return result;
    }

    private static TypeSymbol? ResolveCallArgumentType(
        string text,
        string expression,
        int expressionIndex,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        var variableMatch = CallArgumentVariableRegex().Match(expression.Trim());
        if (!variableMatch.Success) return null;

        var variable = variableMatch.Groups[1].Value;
        if (variable.Equals("$_", StringComparison.OrdinalIgnoreCase))
        {
            var pipelineType = ResolvePipelineElementType(
                text, expressionIndex, functions, documentVariables, inferred);
            if (pipelineType is not null) return pipelineType;
        }

        TypeSymbol? type = null;
        if (variableMatch.Groups[2].Success &&
            documentVariables.TryGetValue(variable, out var indexedCollection))
        {
            type = indexedCollection.ElementType;
        }

        type ??= ResolveForeachElementType(
            text, variable, expressionIndex, functions, documentVariables, inferred);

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

        foreach (Capture member in variableMatch.Groups[3].Captures)
        {
            if (type is null) return null;
            var property = type.Properties?.FirstOrDefault(candidate =>
                candidate.Name.Equals(member.Value, StringComparison.OrdinalIgnoreCase));
            if (property is not null)
            {
                type = property.Type;
            }
            else if (DotNetSymbolCatalog.TryGetMember(type, member.Value, out var dotNetMember))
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
        string variable,
        int expressionIndex,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        foreach (Match loop in ForeachCollectionRegex().Matches(text))
        {
            if (!loop.Groups[1].Value.Equals(variable, StringComparison.OrdinalIgnoreCase) ||
                loop.Index >= expressionIndex)
            {
                continue;
            }

            var openBrace = text.IndexOf('{', loop.Index + loop.Length);
            if (openBrace < 0 || openBrace >= expressionIndex) continue;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < expressionIndex) continue;

            return ResolveCollectionType(
                text,
                loop.Groups[2].Value,
                loop.Index,
                functions,
                documentVariables,
                inferred)?.ElementType;
        }

        return null;
    }

    private static TypeSymbol? ResolvePipelineElementType(
        string text,
        int expressionIndex,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        foreach (Match pipeline in PipelineForEachRegex().Matches(text))
        {
            if (pipeline.Index >= expressionIndex) continue;
            var openBrace = pipeline.Index + pipeline.Length - 1;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < expressionIndex) continue;

            return ResolveCollectionType(
                text,
                pipeline.Groups[1].Value,
                pipeline.Index,
                functions,
                documentVariables,
                inferred)?.ElementType;
        }

        return null;
    }

    private static TypeSymbol? ResolveCollectionType(
        string text,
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
                text, variable, position, functions, documentVariables, inferred);
            return mutatedElement is null
                ? collection
                : new TypeSymbol(collection.Name, collection.ClrType, ElementType: mutatedElement);
        }

        var inferredElement = InferCollectionMutationElementType(
            text, variable, position, functions, documentVariables, inferred);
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
        string collectionVariable,
        int position,
        IReadOnlyList<FunctionModel> functions,
        IReadOnlyDictionary<string, TypeSymbol> documentVariables,
        IReadOnlyDictionary<ParameterKey, TypeSymbol> inferred)
    {
        var elementTypes = new List<TypeSymbol>();
        foreach (Match mutation in Regex.Matches(
            text,
            $@"(?is){Regex.Escape(collectionVariable)}\s*\.\s*Add\s*\(\s*(?:\[pscustomobject\]\s*)?@\{{(.*?)\}}\s*\)",
            RegexOptions.None,
            TimeSpan.FromMilliseconds(100)))
        {
            if (mutation.Index >= position) continue;
            var properties = new List<TypePropertySymbol>();
            foreach (Match entry in HashtableEntryRegex().Matches(mutation.Groups[1].Value))
            {
                var valueIndex = mutation.Groups[1].Index + entry.Groups[2].Index;
                var value = entry.Groups[2].Value.Trim();
                var valueType = ResolveCallArgumentType(
                    text, value, valueIndex, functions, documentVariables, inferred) ??
                    InferAssignedExpression(value, documentVariables);
                properties.Add(new TypePropertySymbol(entry.Groups[1].Value, valueType, IsOptional: false));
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
        Dictionary<string, TypeSymbol> variables)
    {
        foreach (Match assignment in SimpleAssignmentRegex().Matches(body))
        {
            var name = assignment.Groups[1].Value;
            var type = InferAssignedExpression(assignment.Groups[2].Value.Trim(), variables);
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
        int bodyOffset,
        Dictionary<string, TypeSymbol> variables,
        Dictionary<string, TextSpan> definitions,
        List<LspInlayHint> inlayHints)
    {
        foreach (Match assignment in SimpleAssignmentRegex().Matches(body))
        {
            var variable = assignment.Groups[1];
            if (definitions.ContainsKey(variable.Value) ||
                !variables.TryGetValue(variable.Value, out var type) ||
                type == TypeSymbol.Any ||
                type == TypeSymbol.Null)
            {
                continue;
            }

            var characterOffset = bodyOffset + variable.Index;
            var declarationSpan = CreateUtf8Span(text, characterOffset, variable.Length);
            definitions[variable.Value] = declarationSpan;
            var hintByteOffset = Encoding.UTF8.GetByteCount(
                text.AsSpan(0, characterOffset + variable.Length));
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

    private static List<ParsedParameter> ParseParameters(string text, int start, int end)
    {
        var openParenthesis = FindParamOpenParenthesis(text, start, end);
        if (openParenthesis < 0) return [];
        var closeParenthesis = FindMatchingParenthesis(text, openParenthesis, end);
        if (closeParenthesis < 0) return [];

        var contentStart = openParenthesis + 1;
        var content = text[contentStart..closeParenthesis];
        var parameters = new List<ParsedParameter>();
        foreach (Match parameter in TypedParameterRegex().Matches(content))
        {
            var name = parameter.Groups[2];
            parameters.Add(new ParsedParameter(
                name.Value,
                ResolveParameterType(parameter.Groups[1].Value),
                CreateUtf8Span(text, contentStart + name.Index, name.Length)));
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

        var bodyHelp = LeadingHelpBlockRegex().Match(body);
        if (bodyHelp.Success)
        {
            helpText.Add(bodyHelp.Groups[1].Value);
        }

        var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var help in helpText)
        {
            foreach (Match parameterHelp in ParameterHelpRegex().Matches(help))
            {
                var description = parameterHelp.Groups[2].Value.Trim();
                if (description.Length > 0)
                {
                    descriptions[parameterHelp.Groups[1].Value] = description;
                }
            }
        }

        return descriptions;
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
                assignedType != TypeSymbol.Any)
            {
                variables[name] = assignedType;
                definitions.TryAdd(name, occurrenceSpan);
            }

            if (variables.TryGetValue(name, out var type))
            {
                var occurrence = DocumentAnalyzer.CreateOccurrence(
                    name,
                    occurrenceSpan,
                    type.Name,
                    description: null,
                    source,
                    definitions.GetValueOrDefault(name));
                var existing = occurrences.FirstOrDefault(candidate =>
                    candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    candidate.Range == occurrence.Range);
                if (existing is null || existing.TypeName.Equals("any", StringComparison.OrdinalIgnoreCase))
                {
                    if (existing is not null) occurrences.Remove(existing);
                    occurrences.Add(occurrence);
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
            else if (parenthesisDepth == 0 && current is '\r' or '\n' or ';') break;
        }

        type = InferAssignedExpression(text[expressionStart..expressionEnd].Trim(), variables);
        return true;
    }

    private static TypeSymbol InferAssignedExpression(
        string expression,
        IReadOnlyDictionary<string, TypeSymbol> variables)
    {
        if (expression.Length == 0) return TypeSymbol.Any;
        if (OrderedHashtableLiteralRegex().IsMatch(expression)) return TypeSymbol.OrderedDictionary;
        if (HashtableLiteralRegex().IsMatch(expression)) return TypeSymbol.Hashtable;
        if (GetChildItemFileArrayRegex().IsMatch(expression)) return TypeSymbol.FileInfoArray;
        if (GetChildItemDirectoryArrayRegex().IsMatch(expression))
        {
            return new TypeSymbol("DirectoryInfo[]", typeof(DirectoryInfo[]), ElementType: TypeSymbol.DirectoryInfo);
        }
        var newObject = NewObjectRegex().Match(expression);
        if (newObject.Success)
        {
            return DotNetSymbolCatalog.Resolve(newObject.Groups[1].Value) ?? TypeSymbol.Any;
        }
        var constructor = StaticConstructorRegex().Match(expression);
        if (constructor.Success)
        {
            return ResolveParameterType(constructor.Groups[1].Value);
        }
        var staticMethodCall = StaticMethodCallRegex().Match(expression);
        if (staticMethodCall.Success)
        {
            var staticReceiver = ResolveParameterType(staticMethodCall.Groups[1].Value);
            if (staticReceiver != TypeSymbol.Any && DotNetSymbolCatalog.TryGetMember(
                staticReceiver,
                staticMethodCall.Groups[2].Value,
                out var staticMethod,
                staticOnly: true))
            {
                return staticMethod.Type;
            }
        }
        if (MatchesCaptureExpressionRegex().IsMatch(expression)) return TypeSymbol.String;
        if (expression[0] is '\'' or '"') return TypeSymbol.String;
        if (expression.Equals("$true", StringComparison.OrdinalIgnoreCase) ||
            expression.Equals("$false", StringComparison.OrdinalIgnoreCase)) return TypeSymbol.Bool;
        if (long.TryParse(expression, out _)) return TypeSymbol.Int;

        var projection = ForEachObjectMethodProjectionRegex().Match(expression);
        if (projection.Success &&
            variables.TryGetValue(projection.Groups[1].Value, out var projectionReceiver) &&
            DotNetSymbolCatalog.TryGetMember(
                projectionReceiver,
                projection.Groups[2].Value,
                out var projectedMember) &&
            projectedMember.Type != TypeSymbol.Void)
        {
            return CreateArrayType(projectedMember.Type);
        }

        var methodCall = VariableMethodCallRegex().Match(expression);
        if (methodCall.Success &&
            variables.TryGetValue(methodCall.Groups[1].Value, out var receiver) &&
            DotNetSymbolCatalog.TryGetMember(receiver, methodCall.Groups[2].Value, out var method))
        {
            return method.Type;
        }

        var memberChainType = InferVariableMemberChain(expression, variables);
        if (memberChainType is not null) return memberChainType;

        var variable = ReturnVariableRegex().Match(expression);
        return variable.Success && variables.TryGetValue(variable.Groups[1].Value, out var variableType)
            ? variableType
            : TypeSymbol.Any;
    }

    private static TypeSymbol? InferVariableMemberChain(
        string expression,
        IReadOnlyDictionary<string, TypeSymbol> variables)
    {
        var chain = VariableMemberChainExpressionRegex().Match(expression);
        if (!chain.Success || !variables.TryGetValue(chain.Groups[1].Value, out var receiver))
        {
            return null;
        }

        foreach (Capture member in chain.Groups[2].Captures)
        {
            var structuralProperty = receiver.Properties?.FirstOrDefault(property =>
                property.Name.Equals(member.Value, StringComparison.OrdinalIgnoreCase));
            if (structuralProperty is not null)
            {
                receiver = structuralProperty.Type;
            }
            else if (BuiltInMemberCatalog.TryGet(receiver.Name, member.Value, out var definition))
            {
                receiver = definition.InferenceType;
            }
            else if (DotNetSymbolCatalog.TryGetMember(receiver, member.Value, out var dotNetMember))
            {
                receiver = dotNetMember.Type;
            }
            else
            {
                return null;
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
        int bodyOffset,
        Dictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences)
    {
        foreach (Match chain in VariableMemberChainRegex().Matches(body))
        {
            var variable = chain.Groups[1].Value;
            if (!variables.TryGetValue(variable, out var receiver)) continue;

            foreach (Capture member in chain.Groups[2].Captures)
            {
                var name = member.Value;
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

        AddKnownStaticMembers(source, text, body, bodyOffset, occurrences);
    }

    private static void AddKnownStaticMembers(
        SourceText source,
        string text,
        string body,
        int bodyOffset,
        List<SymbolOccurrence> occurrences)
    {
        foreach (Match call in StaticMethodCallRegex().Matches(body))
        {
            var receiver = ResolveParameterType(call.Groups[1].Value);
            if (receiver == TypeSymbol.Any || !DotNetSymbolCatalog.TryGetMember(
                receiver,
                call.Groups[2].Value,
                out var method,
                staticOnly: true))
            {
                continue;
            }

            var member = call.Groups[2];
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                $"::{member.Value}",
                CreateUtf8Span(text, bodyOffset + member.Index - 2, member.Length + 2),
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
        Capture member,
        int offset,
        string text,
        SourceText source,
        List<SymbolOccurrence> occurrences,
        Func<string?>? descriptionProvider = null) => occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
            name,
            CreateUtf8Span(text, offset + member.Index - 1, member.Length + 1),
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
        foreach (Match statement in ReturnStatementRegex().Matches(body))
        {
            var expression = statement.Groups[1].Value.Trim();
            if (expression.Length == 0)
            {
                continue;
            }

            outputTypes.Add(InferReturnedExpression(expression, variables));
        }

        foreach (Match match in StatementSegmentRegex().Matches(body))
        {
            var statement = match.Groups[1].Value.Trim();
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

        if (MatchesCaptureExpressionRegex().IsMatch(expression))
        {
            return TypeSymbol.String;
        }

        var variable = ReturnVariableRegex().Match(expression);
        if (variable.Success && variables.TryGetValue(variable.Groups[1].Value, out var type))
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
            var methodCall = VariableMethodCallRegex().Match(statement);
            if (methodCall.Success &&
                variables.TryGetValue(methodCall.Groups[1].Value, out var methodReceiver) &&
                DotNetSymbolCatalog.TryGetMember(methodReceiver, methodCall.Groups[2].Value, out var method))
            {
                return method.Type == TypeSymbol.Void ? null : method.Type;
            }

            var memberChainType = InferVariableMemberChain(statement, variables);
            if (memberChainType is not null) return memberChainType;
            var member = VariableMemberRegex().Match(statement);
            if (member.Success && variables.TryGetValue(member.Groups[1].Value, out var receiver) &&
                BuiltInMemberCatalog.TryGet(receiver.Name, member.Groups[2].Value, out var memberDefinition))
            {
                return memberDefinition.InferenceType;
            }

            var variable = ReturnVariableRegex().Match(statement);
            return variable.Success && variables.TryGetValue(variable.Groups[1].Value, out var type)
                ? type
                : TypeSymbol.Any;
        }

        var command = LeadingCommandRegex().Match(statement);
        if (!command.Success) return TypeSymbol.Any;

        var name = command.Value;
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
        string name,
        int declarationIndex,
        TypeSymbol returnType,
        string signature,
        IReadOnlyList<FunctionParameter> parameters,
        TextSpan declarationSpan,
        List<SymbolOccurrence> occurrences)
    {
        foreach (Match call in Regex.Matches(
            text,
            $@"(?im)(?<![\w-]){Regex.Escape(name)}(?![\w-])",
            RegexOptions.None,
            TimeSpan.FromMilliseconds(100)))
        {
            if (call.Index == declarationIndex) continue;
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                name,
                CreateUtf8Span(text, call.Index, call.Length),
                returnType.Name,
                "Call to a user-defined PowerShell function.",
                "Function",
                "script",
                signature,
                source,
                declarationSpan));
            AddFunctionParameterOccurrences(source, text, call, name, parameters, occurrences);
        }
    }

    private static void AddFunctionParameterOccurrences(
        SourceText source,
        string text,
        Match call,
        string functionName,
        IReadOnlyList<FunctionParameter> parameters,
        List<SymbolOccurrence> occurrences)
    {
        if (parameters.Count == 0) return;

        var commandEnd = FindCommandEnd(text, call.Index + call.Length);
        var arguments = text[(call.Index + call.Length)..commandEnd];
        foreach (Match argument in NamedArgumentRegex().Matches(arguments))
        {
            var parameter = parameters.FirstOrDefault(candidate =>
                candidate.Name.Equals(argument.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            if (parameter is null) continue;

            var argumentIndex = call.Index + call.Length + argument.Index;
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                $"-{parameter.Name}",
                CreateUtf8Span(text, argumentIndex, argument.Length),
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

    [GeneratedRegex(@"(?im)\bfunction\s+([\w-]+)\s*\{", RegexOptions.None, 100)]
    private static partial Regex FunctionHeaderRegex();

    [GeneratedRegex(@"(?i)\[((?:[^\[\]\r\n]|\[[^\[\]\r\n]*\])+)\]\s*(\$[\w?]+)", RegexOptions.None, 100)]
    private static partial Regex TypedParameterRegex();

    [GeneratedRegex(@"(?is)^\s*<#(.*?)#>", RegexOptions.None, 100)]
    private static partial Regex LeadingHelpBlockRegex();

    [GeneratedRegex(@"(?ims)^\s*\.PARAMETER\s+([\w?]+)\s*\r?\n(.*?)(?=^\s*\.[A-Z]+(?:\s|$)|\z)", RegexOptions.None, 100)]
    private static partial Regex ParameterHelpRegex();

    [GeneratedRegex(@"(?i)(?<![\w-])-([\w?]+)(?![\w-])", RegexOptions.None, 100)]
    private static partial Regex NamedArgumentRegex();

    [GeneratedRegex(@"(?i)\bforeach\s*\(\s*(\$[\w?]+)\s+in\s+(\$[\w?]+)(\s*\.\s*Keys)?\s*\)", RegexOptions.None, 100)]
    private static partial Regex ForeachVariableRegex();

    [GeneratedRegex(@"(?i)\bforeach\s*\(\s*(\$[\w?]+)\s+in\s+(\$[\w?]+)\s*\)", RegexOptions.None, 100)]
    private static partial Regex ForeachCollectionRegex();

    [GeneratedRegex(@"(?i)(\$[\w?]+)\s*\|\s*(?:ForEach-Object|%)\s*\{", RegexOptions.None, 100)]
    private static partial Regex PipelineForEachRegex();

    [GeneratedRegex(@"(?i)(\$[\w?]+)\.([\w]+)", RegexOptions.None, 100)]
    private static partial Regex VariableMemberRegex();

    [GeneratedRegex(@"(?i)(\$[\w?]+)(?:\.([\w]+))+", RegexOptions.None, 100)]
    private static partial Regex VariableMemberChainRegex();

    [GeneratedRegex(@"(?i)^(\$[\w?]+)(?:\.([\w]+))+$", RegexOptions.None, 100)]
    private static partial Regex VariableMemberChainExpressionRegex();

    [GeneratedRegex(@"(?i)^(\$[\w?]+)", RegexOptions.None, 100)]
    private static partial Regex ReturnVariableRegex();

    [GeneratedRegex(@"(?i)^(\$[\w?]+)(?:\s*(\[[^\]\r\n]+\]))?(?:\s*\.\s*([\w]+))*$", RegexOptions.None, 100)]
    private static partial Regex CallArgumentVariableRegex();

    [GeneratedRegex(@"(?is)(?:^|;)\s*([\w]+)\s*=\s*([^;]+)", RegexOptions.None, 100)]
    private static partial Regex HashtableEntryRegex();

    [GeneratedRegex(@"(?i)^\$matches\s*\[[^\]\r\n]+\](?:\.Trim\([^\r\n)]*\))*", RegexOptions.None, 100)]
    private static partial Regex MatchesCaptureExpressionRegex();

    [GeneratedRegex(@"(?i)^\[ordered\]\s*@\{", RegexOptions.None, 100)]
    private static partial Regex OrderedHashtableLiteralRegex();

    [GeneratedRegex(@"^@\{", RegexOptions.None, 100)]
    private static partial Regex HashtableLiteralRegex();

    [GeneratedRegex(@"(?i)^@\(\s*Get-ChildItem\b[^\r\n]*\s-File(?:\s|\)|$)", RegexOptions.None, 100)]
    private static partial Regex GetChildItemFileArrayRegex();

    [GeneratedRegex(@"(?i)^@\(\s*Get-ChildItem\b[^\r\n]*\s-Directory(?:\s|\)|$)", RegexOptions.None, 100)]
    private static partial Regex GetChildItemDirectoryArrayRegex();

    [GeneratedRegex(@"(?i)^\[((?:[^\[\]\r\n]|\[[^\[\]\r\n]*\])+)\]\s*::\s*new\s*\(", RegexOptions.None, 100)]
    private static partial Regex StaticConstructorRegex();

    [GeneratedRegex(@"(?i)\[((?:[^\[\]\r\n]|\[[^\[\]\r\n]*\])+)\]\s*::\s*([\w]+)\s*\(", RegexOptions.None, 100)]
    private static partial Regex StaticMethodCallRegex();

    [GeneratedRegex(@"(?i)^New-Object\s+(?:-TypeName\s+)?([^\s;|]+)", RegexOptions.None, 100)]
    private static partial Regex NewObjectRegex();

    [GeneratedRegex(@"(?i)^(\$[\w?]+)\.([\w]+)\s*\(", RegexOptions.None, 100)]
    private static partial Regex VariableMethodCallRegex();

    [GeneratedRegex(@"(?i)\|\s*(?:ForEach-Object|%)\s*\{\s*(\$[\w?]+)\.([\w]+)\s*\([^{}]*\)\s*\}\s*$", RegexOptions.None, 100)]
    private static partial Regex ForEachObjectMethodProjectionRegex();

    [GeneratedRegex(@"(?im)^\s*(\$[\w?]+)\s*=\s*([^\r\n;]+)", RegexOptions.None, 100)]
    private static partial Regex SimpleAssignmentRegex();

    [GeneratedRegex(@"(?im)\breturn(?:[ \t]+([^\r\n;}]+))?", RegexOptions.None, 100)]
    private static partial Regex ReturnStatementRegex();

    [GeneratedRegex(@"(?m)(?:^|[;{}])[ \t]*([^\r\n;{}]+)", RegexOptions.None, 100)]
    private static partial Regex StatementSegmentRegex();

    [GeneratedRegex(@"^[\w-]+", RegexOptions.None, 100)]
    private static partial Regex LeadingCommandRegex();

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
