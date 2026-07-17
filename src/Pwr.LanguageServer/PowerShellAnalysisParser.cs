namespace Pwr.LanguageServer;

internal readonly record struct EmptyHashtableAssignment(int Position, PowerShellAnalysisToken Variable);

internal readonly record struct HashtableMutation(
    int Position,
    PowerShellAnalysisToken Variable,
    int KeyStart,
    int KeyLength,
    int ValueStart,
    int ValueLength);

internal readonly record struct PowerShellFunctionHeader(
    int Position,
    PowerShellAnalysisToken Name,
    PowerShellAnalysisToken OpenBrace);

internal readonly record struct PowerShellTypedParameter(
    int TypeStart,
    int TypeLength,
    PowerShellAnalysisToken Variable);

internal readonly record struct PowerShellScopedParameter(
    PowerShellAnalysisToken Variable,
    int ScopeStart,
    int ScopeEnd);

internal readonly record struct PowerShellNamedArgument(
    int Start,
    int Length,
    PowerShellAnalysisToken Name);

internal readonly record struct PowerShellTextRange(int Start, int Length)
{
    public int End => Start + Length;
}

internal sealed record PowerShellVariableMemberChain(
    PowerShellAnalysisToken Variable,
    IReadOnlyList<PowerShellAnalysisToken> Members,
    int End);

internal readonly record struct PowerShellStaticMemberCall(
    int TypeStart,
    int TypeLength,
    PowerShellAnalysisToken Member,
    bool HasArguments);

internal readonly record struct PowerShellVariableMethodCall(
    PowerShellAnalysisToken Variable,
    PowerShellAnalysisToken Method);

internal readonly record struct PowerShellForeachLoop(
    int Start,
    int End,
    PowerShellAnalysisToken Variable,
    PowerShellAnalysisToken Collection,
    bool EnumeratesKeys);

internal readonly record struct PowerShellPipelineForEach(
    int Start,
    PowerShellAnalysisToken Collection,
    PowerShellAnalysisToken OpenBrace);

internal sealed record PowerShellVariableReference(
    PowerShellAnalysisToken Variable,
    bool IsIndexed,
    IReadOnlyList<PowerShellAnalysisToken> Members);

internal readonly record struct PowerShellAssignment(
    PowerShellAnalysisToken Variable,
    int ExpressionStart,
    int ExpressionLength);

internal readonly record struct PowerShellExpressionRange(int Start, int Length);

internal readonly record struct PowerShellHashtableEntry(
    PowerShellAnalysisToken Name,
    int ValueStart,
    int ValueLength);

internal readonly record struct PowerShellCollectionMutation(
    int Start,
    int ContentStart,
    int ContentLength);

/// <summary>
/// Parses the syntax facts needed by PowerShell semantic enrichment from a single lexical pass.
/// It intentionally accepts incomplete documents because it runs while users are editing.
/// </summary>
internal sealed class PowerShellAnalysisParser
{
    private readonly string _text;
    private readonly List<PowerShellAnalysisToken> _tokens;

    public PowerShellAnalysisParser(string text)
    {
        _text = text;
        _tokens = PowerShellAnalysisLexer.Lex(text);
    }

    public IEnumerable<PowerShellAnalysisToken> Variables =>
        _tokens.Where(token => token.Kind == PowerShellAnalysisTokenKind.Variable);

    public IEnumerable<PowerShellScopedParameter> ParseScopedParameters()
    {
        var braces = new Stack<int>();
        for (var index = 0; index + 1 < _tokens.Count; index++)
        {
            if (_tokens[index].Kind == PowerShellAnalysisTokenKind.OpenBrace)
            {
                braces.Push(index);
                continue;
            }

            if (_tokens[index].Kind == PowerShellAnalysisTokenKind.CloseBrace)
            {
                if (braces.Count > 0) braces.Pop();
                continue;
            }

            if (!IsWord(index, "param") ||
                _tokens[index + 1].Kind != PowerShellAnalysisTokenKind.OpenParenthesis)
            {
                continue;
            }

            var closeParenthesis = FindClosingToken(
                index + 1,
                PowerShellAnalysisTokenKind.OpenParenthesis,
                PowerShellAnalysisTokenKind.CloseParenthesis);
            if (closeParenthesis < 0) continue;

            var scopeStart = 0;
            var scopeEnd = _text.Length;
            if (braces.TryPeek(out var openBrace))
            {
                var closeBrace = FindClosingToken(
                    openBrace,
                    PowerShellAnalysisTokenKind.OpenBrace,
                    PowerShellAnalysisTokenKind.CloseBrace);
                scopeStart = _tokens[openBrace].Start;
                scopeEnd = closeBrace < 0 ? _text.Length : _tokens[closeBrace].End;
            }

            var expectingParameter = true;
            var nestedParentheses = 0;
            for (var cursor = index + 2; cursor < closeParenthesis; cursor++)
            {
                var token = _tokens[cursor];
                if (token.Kind == PowerShellAnalysisTokenKind.OpenParenthesis) nestedParentheses++;
                else if (token.Kind == PowerShellAnalysisTokenKind.CloseParenthesis) nestedParentheses--;
                else if (token.Kind == PowerShellAnalysisTokenKind.Comma && nestedParentheses == 0)
                {
                    expectingParameter = true;
                }
                else if (token.Kind == PowerShellAnalysisTokenKind.Variable && expectingParameter)
                {
                    yield return new PowerShellScopedParameter(token, scopeStart, scopeEnd);
                    expectingParameter = false;
                }
            }

            index = closeParenthesis;
        }
    }

    public IEnumerable<PowerShellFunctionHeader> ParseFunctionHeaders()
    {
        for (var index = 0; index + 2 < _tokens.Count; index++)
        {
            if (!IsWord(index, "function") ||
                _tokens[index + 1].Kind != PowerShellAnalysisTokenKind.Word ||
                !Is(index + 2, PowerShellAnalysisTokenKind.OpenBrace))
            {
                continue;
            }

            yield return new PowerShellFunctionHeader(
                _tokens[index].Start,
                _tokens[index + 1],
                _tokens[index + 2]);
        }
    }

    public IEnumerable<PowerShellTypedParameter> ParseTypedParameters(int start, int end)
    {
        for (var index = FindTokenIndex(start); index < _tokens.Count && _tokens[index].Start < end; index++)
        {
            if (!Is(index, PowerShellAnalysisTokenKind.OpenBracket)) continue;
            var closeIndex = FindClosingToken(
                index,
                PowerShellAnalysisTokenKind.OpenBracket,
                PowerShellAnalysisTokenKind.CloseBracket);
            if (closeIndex < 0 || closeIndex + 1 >= _tokens.Count || _tokens[closeIndex].End > end ||
                _tokens[closeIndex + 1].Kind != PowerShellAnalysisTokenKind.Variable)
            {
                continue;
            }

            var variable = _tokens[closeIndex + 1];
            if (variable.Start >= end) continue;
            yield return new PowerShellTypedParameter(
                _tokens[index].End,
                _tokens[closeIndex].Start - _tokens[index].End,
                variable);
            index = closeIndex + 1;
        }
    }

    public IEnumerable<PowerShellAnalysisToken> FindWords(string value, int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        for (var index = FindTokenIndex(start); index < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (_tokens[index].Kind == PowerShellAnalysisTokenKind.Word &&
                TokenTextEquals(_tokens[index], value))
            {
                yield return _tokens[index];
            }
        }
    }

    public IEnumerable<PowerShellNamedArgument> ParseNamedArguments(int start, int end)
    {
        for (var index = FindTokenIndex(start); index + 1 < _tokens.Count && _tokens[index].Start < end; index++)
        {
            var dash = _tokens[index];
            var name = _tokens[index + 1];
            if (dash.Kind != PowerShellAnalysisTokenKind.Other || _text[dash.Start] != '-' ||
                name.Kind != PowerShellAnalysisTokenKind.Word || name.Start >= end ||
                dash.End != name.Start)
            {
                continue;
            }

            yield return new PowerShellNamedArgument(dash.Start, name.End - dash.Start, name);
            index++;
        }
    }

    public PowerShellTextRange? FindNamedVariableArgument(int start, int end, string parameterName)
    {
        foreach (var argument in ParseNamedArguments(start, end))
        {
            if (!TokenTextEquals(argument.Name, parameterName)) continue;
            var index = FindTokenIndex(argument.Start + argument.Length);
            if (index >= _tokens.Count || _tokens[index].Start >= end ||
                _tokens[index].Kind != PowerShellAnalysisTokenKind.Variable)
            {
                return null;
            }

            var expressionStart = _tokens[index].Start;
            var expressionEnd = _tokens[index].End;
            index++;
            if (index < _tokens.Count && _tokens[index].Start < end &&
                _tokens[index].Kind == PowerShellAnalysisTokenKind.OpenBracket)
            {
                var close = FindClosingToken(
                    index,
                    PowerShellAnalysisTokenKind.OpenBracket,
                    PowerShellAnalysisTokenKind.CloseBracket);
                if (close < 0 || _tokens[close].End > end) return null;
                expressionEnd = _tokens[close].End;
                index = close + 1;
            }

            while (index + 1 < _tokens.Count && _tokens[index + 1].Start < end &&
                   _tokens[index].Kind == PowerShellAnalysisTokenKind.Dot &&
                   _tokens[index + 1].Kind == PowerShellAnalysisTokenKind.Word)
            {
                expressionEnd = _tokens[index + 1].End;
                index += 2;
            }

            return new PowerShellTextRange(expressionStart, expressionEnd - expressionStart);
        }

        return null;
    }

    public IEnumerable<PowerShellVariableMemberChain> ParseVariableMemberChains(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        for (var index = FindTokenIndex(start); index < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (_tokens[index].Kind != PowerShellAnalysisTokenKind.Variable) continue;
            var members = new List<PowerShellAnalysisToken>();
            var cursor = index + 1;
            while (cursor + 1 < _tokens.Count && _tokens[cursor + 1].Start < limit &&
                   _tokens[cursor].Kind == PowerShellAnalysisTokenKind.Dot &&
                   _tokens[cursor + 1].Kind == PowerShellAnalysisTokenKind.Word)
            {
                members.Add(_tokens[cursor + 1]);
                cursor += 2;
            }

            if (members.Count == 0) continue;
            yield return new PowerShellVariableMemberChain(_tokens[index], members, members[^1].End);
            index = cursor - 1;
        }
    }

    public PowerShellVariableMemberChain? ParseCompleteVariableMemberChain()
    {
        var chain = ParseVariableMemberChains().FirstOrDefault();
        if (chain is null || chain.Variable.Start != 0 || chain.End != _text.Length) return null;
        return chain;
    }

    public IEnumerable<PowerShellStaticMemberCall> ParseStaticMemberCalls(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        for (var index = FindTokenIndex(start); index + 3 < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (_tokens[index].Kind != PowerShellAnalysisTokenKind.OpenBracket) continue;
            var close = FindClosingToken(
                index,
                PowerShellAnalysisTokenKind.OpenBracket,
                PowerShellAnalysisTokenKind.CloseBracket);
            if (close < 0 || close + 2 >= _tokens.Count || _tokens[close].End > limit ||
                _tokens[close + 1].Kind != PowerShellAnalysisTokenKind.ColonColon ||
                _tokens[close + 2].Kind != PowerShellAnalysisTokenKind.Word)
            {
                continue;
            }

            var hasArguments = close + 3 < _tokens.Count &&
                _tokens[close + 3].Start < limit &&
                _tokens[close + 3].Kind == PowerShellAnalysisTokenKind.OpenParenthesis;
            yield return new PowerShellStaticMemberCall(
                _tokens[index].End,
                _tokens[close].Start - _tokens[index].End,
                _tokens[close + 2],
                hasArguments);
            index = close + 2;
        }
    }

    public PowerShellAnalysisToken? LeadingVariable()
    {
        return _tokens.Count > 0 && _tokens[0].Start == 0 &&
            _tokens[0].Kind == PowerShellAnalysisTokenKind.Variable
                ? _tokens[0]
                : null;
    }

    public PowerShellAnalysisToken? LeadingWord()
    {
        return _tokens.Count > 0 && _tokens[0].Start == 0 &&
            _tokens[0].Kind == PowerShellAnalysisTokenKind.Word
                ? _tokens[0]
                : null;
    }

    public PowerShellVariableMethodCall? ParseLeadingVariableMethodCall()
    {
        if (_tokens.Count < 4 || _tokens[0].Start != 0 ||
            _tokens[0].Kind != PowerShellAnalysisTokenKind.Variable ||
            _tokens[1].Kind != PowerShellAnalysisTokenKind.Dot ||
            _tokens[2].Kind != PowerShellAnalysisTokenKind.Word ||
            _tokens[3].Kind != PowerShellAnalysisTokenKind.OpenParenthesis)
        {
            return null;
        }

        return new PowerShellVariableMethodCall(_tokens[0], _tokens[2]);
    }

    public PowerShellVariableMethodCall? ParseForEachObjectMethodProjection()
    {
        for (var index = 0; index + 6 < _tokens.Count; index++)
        {
            if (_tokens[index].Kind != PowerShellAnalysisTokenKind.Pipe) continue;
            var command = _tokens[index + 1];
            if (!((command.Kind == PowerShellAnalysisTokenKind.Word && TokenTextEquals(command, "ForEach-Object")) ||
                  (command.Kind == PowerShellAnalysisTokenKind.Other && _text[command.Start] == '%')) ||
                _tokens[index + 2].Kind != PowerShellAnalysisTokenKind.OpenBrace ||
                _tokens[index + 3].Kind != PowerShellAnalysisTokenKind.Variable ||
                _tokens[index + 4].Kind != PowerShellAnalysisTokenKind.Dot ||
                _tokens[index + 5].Kind != PowerShellAnalysisTokenKind.Word ||
                _tokens[index + 6].Kind != PowerShellAnalysisTokenKind.OpenParenthesis)
            {
                continue;
            }

            return new PowerShellVariableMethodCall(_tokens[index + 3], _tokens[index + 5]);
        }

        return null;
    }

    public IEnumerable<PowerShellForeachLoop> ParseForeachLoops(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        for (var index = FindTokenIndex(start); index + 5 < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (!IsWord(index, "foreach") ||
                !Is(index + 1, PowerShellAnalysisTokenKind.OpenParenthesis) ||
                _tokens[index + 2].Kind != PowerShellAnalysisTokenKind.Variable ||
                !IsWord(index + 3, "in") ||
                _tokens[index + 4].Kind != PowerShellAnalysisTokenKind.Variable)
            {
                continue;
            }

            var cursor = index + 5;
            var enumeratesKeys = false;
            if (cursor + 1 < _tokens.Count &&
                _tokens[cursor].Kind == PowerShellAnalysisTokenKind.Dot &&
                IsWord(cursor + 1, "Keys"))
            {
                enumeratesKeys = true;
                cursor += 2;
            }

            if (!Is(cursor, PowerShellAnalysisTokenKind.CloseParenthesis) || _tokens[cursor].End > limit) continue;
            yield return new PowerShellForeachLoop(
                _tokens[index].Start,
                _tokens[cursor].End,
                _tokens[index + 2],
                _tokens[index + 4],
                enumeratesKeys);
            index = cursor;
        }
    }

    public PowerShellVariableReference? ParseCompleteVariableReference()
    {
        if (_tokens.Count == 0 || _tokens[0].Start != 0 ||
            _tokens[0].Kind != PowerShellAnalysisTokenKind.Variable)
        {
            return null;
        }

        var index = 1;
        var indexed = false;
        if (index < _tokens.Count && _tokens[index].Kind == PowerShellAnalysisTokenKind.OpenBracket)
        {
            var close = FindClosingToken(
                index,
                PowerShellAnalysisTokenKind.OpenBracket,
                PowerShellAnalysisTokenKind.CloseBracket);
            if (close < 0) return null;
            indexed = true;
            index = close + 1;
        }

        var members = new List<PowerShellAnalysisToken>();
        while (index + 1 < _tokens.Count &&
               _tokens[index].Kind == PowerShellAnalysisTokenKind.Dot &&
               _tokens[index + 1].Kind == PowerShellAnalysisTokenKind.Word)
        {
            members.Add(_tokens[index + 1]);
            index += 2;
        }

        if (index != _tokens.Count || _tokens[^1].End != _text.Length) return null;
        return new PowerShellVariableReference(_tokens[0], indexed, members);
    }

    public IEnumerable<PowerShellAssignment> ParseLineAssignments(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        for (var index = FindTokenIndex(start); index + 2 < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            var variable = _tokens[index];
            if (variable.Kind != PowerShellAnalysisTokenKind.Variable ||
                _tokens[index + 1].Kind != PowerShellAnalysisTokenKind.Equals ||
                !IsAtIndentedLineStart(variable.Start))
            {
                continue;
            }

            var expressionStart = _tokens[index + 1].End;
            while (expressionStart < limit && char.IsWhiteSpace(_text[expressionStart]) &&
                   _text[expressionStart] is not ('\r' or '\n')) expressionStart++;
            var expressionEnd = limit;
            for (var cursor = index + 2; cursor < _tokens.Count && _tokens[cursor].Start < limit; cursor++)
            {
                if (_tokens[cursor].Kind is PowerShellAnalysisTokenKind.NewLine or PowerShellAnalysisTokenKind.Semicolon)
                {
                    expressionEnd = _tokens[cursor].Start;
                    break;
                }
            }

            while (expressionEnd > expressionStart && char.IsWhiteSpace(_text[expressionEnd - 1])) expressionEnd--;
            if (expressionEnd > expressionStart)
            {
                yield return new PowerShellAssignment(variable, expressionStart, expressionEnd - expressionStart);
            }
        }
    }

    public IEnumerable<PowerShellExpressionRange> ParseReturnExpressions(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        foreach (var token in FindWords("return", start, limit))
        {
            var expressionStart = token.End;
            while (expressionStart < limit && _text[expressionStart] is ' ' or '\t') expressionStart++;
            var expressionEnd = FindStatementBoundary(expressionStart, limit);
            while (expressionEnd > expressionStart && char.IsWhiteSpace(_text[expressionEnd - 1])) expressionEnd--;
            yield return new PowerShellExpressionRange(expressionStart, expressionEnd - expressionStart);
        }
    }

    public IEnumerable<PowerShellExpressionRange> ParseStatementSegments(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        var segmentStart = FindTokenIndex(start);
        for (var index = segmentStart; index <= _tokens.Count; index++)
        {
            var atEnd = index == _tokens.Count || _tokens[index].Start >= limit;
            var boundary = !atEnd && _tokens[index].Kind is
                PowerShellAnalysisTokenKind.NewLine or
                PowerShellAnalysisTokenKind.Semicolon or
                PowerShellAnalysisTokenKind.OpenBrace or
                PowerShellAnalysisTokenKind.CloseBrace;
            if (!atEnd && !boundary) continue;

            if (index > segmentStart)
            {
                var first = _tokens[segmentStart];
                var last = _tokens[index - 1];
                if (first.Start >= start && first.Start < limit)
                {
                    yield return new PowerShellExpressionRange(first.Start, last.End - first.Start);
                }
            }

            segmentStart = index + 1;
            if (atEnd) yield break;
        }
    }

    public IEnumerable<PowerShellHashtableEntry> ParseHashtableEntries(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        var atEntryStart = true;
        for (var index = FindTokenIndex(start); index + 2 < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (_tokens[index].Kind == PowerShellAnalysisTokenKind.Semicolon)
            {
                atEntryStart = true;
                continue;
            }

            if (!atEntryStart) continue;
            if (_tokens[index].Kind != PowerShellAnalysisTokenKind.Word ||
                _tokens[index + 1].Kind != PowerShellAnalysisTokenKind.Equals)
            {
                atEntryStart = false;
                continue;
            }

            var valueStart = _tokens[index + 1].End;
            while (valueStart < limit && char.IsWhiteSpace(_text[valueStart])) valueStart++;
            var valueEnd = limit;
            for (var cursor = index + 2; cursor < _tokens.Count && _tokens[cursor].Start < limit; cursor++)
            {
                if (_tokens[cursor].Kind == PowerShellAnalysisTokenKind.Semicolon)
                {
                    valueEnd = _tokens[cursor].Start;
                    break;
                }
            }

            while (valueEnd > valueStart && char.IsWhiteSpace(_text[valueEnd - 1])) valueEnd--;
            if (valueEnd > valueStart)
            {
                yield return new PowerShellHashtableEntry(_tokens[index], valueStart, valueEnd - valueStart);
            }

            atEntryStart = false;
        }
    }

    public IEnumerable<PowerShellCollectionMutation> ParseCollectionAdditions(string variableName)
    {
        for (var index = 0; index + 5 < _tokens.Count; index++)
        {
            if (_tokens[index].Kind != PowerShellAnalysisTokenKind.Variable ||
                !TokenTextEquals(_tokens[index], variableName) ||
                _tokens[index + 1].Kind != PowerShellAnalysisTokenKind.Dot ||
                !IsWord(index + 2, "Add") ||
                _tokens[index + 3].Kind != PowerShellAnalysisTokenKind.OpenParenthesis)
            {
                continue;
            }

            var cursor = index + 4;
            if (cursor + 2 < _tokens.Count &&
                _tokens[cursor].Kind == PowerShellAnalysisTokenKind.OpenBracket &&
                IsWord(cursor + 1, "pscustomobject") &&
                _tokens[cursor + 2].Kind == PowerShellAnalysisTokenKind.CloseBracket)
            {
                cursor += 3;
            }

            if (cursor >= _tokens.Count || _tokens[cursor].Kind != PowerShellAnalysisTokenKind.AtBrace) continue;
            var close = FindClosingBraceToken(cursor);
            if (close < 0 || close + 1 >= _tokens.Count ||
                _tokens[close + 1].Kind != PowerShellAnalysisTokenKind.CloseParenthesis)
            {
                continue;
            }

            yield return new PowerShellCollectionMutation(
                _tokens[index].Start,
                _tokens[cursor].End,
                _tokens[close].Start - _tokens[cursor].End);
            index = close + 1;
        }
    }

    public IEnumerable<PowerShellPipelineForEach> ParsePipelineForEachBlocks(int start = 0, int? end = null)
    {
        var limit = end ?? _text.Length;
        for (var index = FindTokenIndex(start); index + 3 < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (_tokens[index].Kind != PowerShellAnalysisTokenKind.Variable ||
                _tokens[index + 1].Kind != PowerShellAnalysisTokenKind.Pipe ||
                !((IsWord(index + 2, "ForEach-Object")) ||
                  (_tokens[index + 2].Kind == PowerShellAnalysisTokenKind.Other &&
                   _text[_tokens[index + 2].Start] == '%')) ||
                _tokens[index + 3].Kind != PowerShellAnalysisTokenKind.OpenBrace ||
                _tokens[index + 3].End > limit)
            {
                continue;
            }

            yield return new PowerShellPipelineForEach(
                _tokens[index].Start,
                _tokens[index],
                _tokens[index + 3]);
            index += 3;
        }
    }

    public IEnumerable<EmptyHashtableAssignment> ParseEmptyHashtableAssignments()
    {
        for (var index = 0; index < _tokens.Count; index++)
        {
            var variable = _tokens[index];
            if (variable.Kind != PowerShellAnalysisTokenKind.Variable ||
                !Is(index + 1, PowerShellAnalysisTokenKind.Equals))
            {
                continue;
            }

            var valueIndex = index + 2;
            if (IsWord(valueIndex, "ordered") &&
                Is(valueIndex + 1, PowerShellAnalysisTokenKind.OpenBracket))
            {
                continue;
            }

            if (Is(valueIndex, PowerShellAnalysisTokenKind.OpenBracket) &&
                IsWord(valueIndex + 1, "ordered") &&
                Is(valueIndex + 2, PowerShellAnalysisTokenKind.CloseBracket))
            {
                valueIndex += 3;
            }

            if (Is(valueIndex, PowerShellAnalysisTokenKind.AtBrace) &&
                Is(valueIndex + 1, PowerShellAnalysisTokenKind.CloseBrace))
            {
                yield return new EmptyHashtableAssignment(variable.Start, variable);
            }
        }
    }

    public IEnumerable<HashtableMutation> ParseHashtableMutations()
    {
        for (var index = 0; index + 4 < _tokens.Count; index++)
        {
            var variable = _tokens[index];
            if (variable.Kind != PowerShellAnalysisTokenKind.Variable ||
                !Is(index + 1, PowerShellAnalysisTokenKind.OpenBracket) ||
                _tokens[index + 2].Kind != PowerShellAnalysisTokenKind.String ||
                !Is(index + 3, PowerShellAnalysisTokenKind.CloseBracket) ||
                !Is(index + 4, PowerShellAnalysisTokenKind.Equals))
            {
                continue;
            }

            var keyToken = _tokens[index + 2];
            if (keyToken.Length < 2) continue;
            var valueStart = _tokens[index + 4].End;
            var valueEnd = FindExpressionEnd(index + 5, valueStart);
            while (valueStart < valueEnd && char.IsWhiteSpace(_text[valueStart])) valueStart++;
            while (valueEnd > valueStart && char.IsWhiteSpace(_text[valueEnd - 1])) valueEnd--;
            if (valueStart == valueEnd) continue;

            yield return new HashtableMutation(
                variable.Start,
                variable,
                keyToken.Start + 1,
                keyToken.Length - 2,
                valueStart,
                valueEnd - valueStart);
        }
    }

    private int FindExpressionEnd(int tokenIndex, int fallback)
    {
        var parenthesisDepth = 0;
        var bracketDepth = 0;
        for (var index = tokenIndex; index < _tokens.Count; index++)
        {
            var token = _tokens[index];
            switch (token.Kind)
            {
                case PowerShellAnalysisTokenKind.OpenParenthesis:
                case PowerShellAnalysisTokenKind.AtParenthesis:
                    parenthesisDepth++;
                    break;
                case PowerShellAnalysisTokenKind.CloseParenthesis when parenthesisDepth > 0:
                    parenthesisDepth--;
                    break;
                case PowerShellAnalysisTokenKind.OpenBracket:
                    bracketDepth++;
                    break;
                case PowerShellAnalysisTokenKind.CloseBracket when bracketDepth > 0:
                    bracketDepth--;
                    break;
                case PowerShellAnalysisTokenKind.NewLine:
                case PowerShellAnalysisTokenKind.Semicolon:
                case PowerShellAnalysisTokenKind.CloseBrace when parenthesisDepth == 0 && bracketDepth == 0:
                    return token.Start;
            }
        }

        return _text.Length > fallback ? _text.Length : fallback;
    }

    private int FindTokenIndex(int position)
    {
        var low = 0;
        var high = _tokens.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (_tokens[middle].Start < position) low = middle + 1;
            else high = middle;
        }

        return low;
    }

    private int FindClosingToken(
        int openIndex,
        PowerShellAnalysisTokenKind openKind,
        PowerShellAnalysisTokenKind closeKind)
    {
        var depth = 0;
        for (var index = openIndex; index < _tokens.Count; index++)
        {
            if (_tokens[index].Kind == openKind) depth++;
            else if (_tokens[index].Kind == closeKind && --depth == 0) return index;
        }

        return -1;
    }

    private int FindClosingBraceToken(int openIndex)
    {
        var depth = 1;
        for (var index = openIndex + 1; index < _tokens.Count; index++)
        {
            if (_tokens[index].Kind is PowerShellAnalysisTokenKind.OpenBrace or PowerShellAnalysisTokenKind.AtBrace) depth++;
            else if (_tokens[index].Kind == PowerShellAnalysisTokenKind.CloseBrace && --depth == 0) return index;
        }

        return -1;
    }

    private int FindStatementBoundary(int start, int limit)
    {
        for (var index = FindTokenIndex(start); index < _tokens.Count && _tokens[index].Start < limit; index++)
        {
            if (_tokens[index].Kind is PowerShellAnalysisTokenKind.NewLine or
                PowerShellAnalysisTokenKind.Semicolon or
                PowerShellAnalysisTokenKind.CloseBrace)
            {
                return _tokens[index].Start;
            }
        }

        return limit;
    }

    private bool Is(int index, PowerShellAnalysisTokenKind kind) =>
        index < _tokens.Count && _tokens[index].Kind == kind;

    private bool IsWord(int index, string value) =>
        index < _tokens.Count &&
        _tokens[index].Kind == PowerShellAnalysisTokenKind.Word &&
        TokenTextEquals(_tokens[index], value);

    private bool TokenTextEquals(PowerShellAnalysisToken token, string value) =>
        _text.AsSpan(token.Start, token.Length).Equals(value, StringComparison.OrdinalIgnoreCase);

    private bool IsAtIndentedLineStart(int position)
    {
        for (var index = position - 1; index >= 0 && _text[index] is not ('\r' or '\n'); index--)
        {
            if (!char.IsWhiteSpace(_text[index])) return false;
        }

        return true;
    }
}
