using Pwr.Language.Diagnostics;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Lexing;
using Pwr.Language.Syntax.Statements;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Parsing;

internal sealed class Parser : IDisposable
{
    private const int MaximumNestingDepth = 256;
    private readonly SourceText _source;
    private readonly LexedToken[] _tokens;
    private readonly int _tokenCount;
    private readonly GreenNodeArena _arena;
    private readonly DiagnosticBag _diagnostics = new();
    private int _position;
    private int _groupDepth;
    private int _expressionDepth;

    public Parser(SourceText source, LanguageOptions options)
    {
        _source = source;
        _arena = new GreenNodeArena(Math.Max(32, source.Length / 32));
        var estimatedTokenCount = Math.Max(64, source.Length / 4);
        var tokens = new TokenBuffer(estimatedTokenCount);
        var lexer = new Lexer(source, options);
        try
        {
            LexedToken token;
            do
            {
                token = lexer.Lex();
                if (token.Kind != SyntaxKind.BadToken)
                {
                    tokens.Add(token);
                }
            }
            while (token.Kind != SyntaxKind.EndOfFileToken);

            _tokens = tokens.Detach(out _tokenCount);
        }
        finally
        {
            tokens.Dispose();
        }
        _diagnostics.AddRange(lexer.Diagnostics);
    }

    public DiagnosticBag Diagnostics => _diagnostics;

    public int TokenCount => _tokenCount;

    public GreenNodeArena Arena => _arena;

    private LexedToken Current => Peek(0);

    private LexedToken Peek(int offset)
    {
        var index = _position + offset;
        return index >= _tokenCount ? _tokens[_tokenCount - 1] : _tokens[index];
    }

    public CompilationUnitSyntax ParseCompilationUnit()
    {
        var statements = new List<StatementSyntax>();
        SkipSeparators();

        while (Current.Kind != SyntaxKind.EndOfFileToken)
        {
            var startPosition = _position;
            statements.Add(ParseStatement());

            if (startPosition == _position)
            {
                NextRawToken();
            }

            if (!IsSeparator(Current.Kind) && Current.Kind != SyntaxKind.EndOfFileToken)
            {
                _diagnostics.Report(Current.Span, $"Expected a statement separator, found '{GetText(Current)}'.");
                NextRawToken();
            }

            SkipSeparators();
        }

        return new CompilationUnitSyntax(statements, MatchToken(SyntaxKind.EndOfFileToken));
    }

    private StatementSyntax ParseStatement()
    {
        if (Current.Kind == SyntaxKind.LetKeyword)
        {
            return ParseLetStatement();
        }

        if (Current.Kind == SyntaxKind.VariableToken && Peek(1).Kind == SyntaxKind.EqualsToken &&
            (IsSimpleExpressionStatement(offset: 2) || IsCommandExpressionStatement(offset: 2) ||
             Peek(2).Kind is SyntaxKind.AtParenthesisToken or SyntaxKind.AtBraceToken))
        {
            return ParseAssignmentStatement();
        }

        if (IsSimpleExpressionStatement(offset: 0) || IsMemberExpressionStatement())
        {
            return new ExpressionStatementSyntax(ParseExpression());
        }

        return IsCompoundStart(Current.Kind)
            ? ParseCompoundStatement()
            : ParseGenericStatement();
    }

    private GenericStatementSyntax ParseGenericStatement()
    {
        var elements = ParseStructuralElements(stopAtStatementTerminator: true);
        return new GenericStatementSyntax(elements.Span, _arena, elements.FirstGroup);
    }

    private CompoundStatementSyntax ParseCompoundStatement()
    {
        var leadingKind = Current.Kind;
        var first = ParseStructuralElements(stopAtStatementTerminator: true);
        var firstGroup = first.FirstGroup;
        var lastGroup = first.LastGroup;
        var spanStart = first.Span.Start;
        var spanEnd = first.Span.End;

        while (CanHaveContinuation(leadingKind))
        {
            var savedPosition = _position;
            while (IsSeparator(Current.Kind))
            {
                NextRawToken();
            }

            if (!IsContinuation(leadingKind, Current.Kind))
            {
                _position = savedPosition;
                return new CompoundStatementSyntax(TextSpan.FromBounds(spanStart, spanEnd), _arena, firstGroup);
            }

            if (_position == savedPosition)
            {
                break;
            }

            var continuation = ParseStructuralElements(stopAtStatementTerminator: true);
            AppendGroups(ref firstGroup, ref lastGroup, continuation.FirstGroup, continuation.LastGroup);
            spanEnd = continuation.Span.End;
        }

        return new CompoundStatementSyntax(TextSpan.FromBounds(spanStart, spanEnd), _arena, firstGroup);
    }

    private StructuralElements ParseStructuralElements(bool stopAtStatementTerminator, SyntaxKind? closeKind = null)
    {
        var start = Current.Span.Start;
        var end = start;
        var firstGroup = GreenNodeArena.None;
        var lastGroup = GreenNodeArena.None;
        while (Current.Kind != SyntaxKind.EndOfFileToken && Current.Kind != closeKind)
        {
            if (stopAtStatementTerminator && IsSeparator(Current.Kind))
            {
                break;
            }

            if (TryGetCloseKind(Current.Kind, out _))
            {
                var group = ParseTokenGroup();
                AppendGroup(ref firstGroup, ref lastGroup, group);
                end = GetGroupSpan(group).End;
                continue;
            }

            if (IsClosingToken(Current.Kind))
            {
                _diagnostics.Report(Current.Span, $"Unexpected closing token '{GetText(Current)}'.");
            }

            end = NextRawToken().Span.End;
        }

        return new StructuralElements(TextSpan.FromBounds(start, end), firstGroup, lastGroup);
    }

    private int ParseTokenGroup()
    {
        var open = NextRawToken();
        _ = TryGetCloseKind(open.Kind, out var expectedClose);
        if (_groupDepth >= MaximumNestingDepth)
        {
            _diagnostics.Report(open.Span, $"Maximum nesting depth of {MaximumNestingDepth} exceeded.");
            var recoveredClose = SkipDeepTokenGroup(expectedClose);
            return _arena.Add(new GreenNode(
                open.Kind,
                open.Span,
                recoveredClose.Kind,
                recoveredClose.Span,
                GreenNodeArena.None,
                GreenNodeArena.None));
        }

        _groupDepth++;
        try
        {
            var elements = ParseStructuralElements(stopAtStatementTerminator: false, expectedClose);
            var close = MatchRawToken(expectedClose);
            return _arena.Add(new GreenNode(
                open.Kind,
                open.Span,
                close.Kind,
                close.Span,
                elements.FirstGroup,
                GreenNodeArena.None));
        }
        finally
        {
            _groupDepth--;
        }
    }

    private LetStatementSyntax ParseLetStatement()
    {
        var keyword = MatchToken(SyntaxKind.LetKeyword);
        var variable = MatchToken(SyntaxKind.VariableToken);
        var colon = MatchToken(SyntaxKind.ColonToken);
        var type = MatchToken(SyntaxKind.IdentifierToken);
        var equals = MatchToken(SyntaxKind.EqualsToken);
        var initializer = ParseExpression();
        return new LetStatementSyntax(keyword, variable, colon, type, equals, initializer);
    }

    private AssignmentStatementSyntax ParseAssignmentStatement()
    {
        var variable = MatchToken(SyntaxKind.VariableToken);
        var equals = MatchToken(SyntaxKind.EqualsToken);
        var expression = ParseExpression();
        return new AssignmentStatementSyntax(variable, equals, expression);
    }

    private ExpressionSyntax ParseExpression(int parentPrecedence = 0)
    {
        if (_expressionDepth >= MaximumNestingDepth)
        {
            _diagnostics.Report(Current.Span, $"Maximum expression depth of {MaximumNestingDepth} exceeded.");
            var span = Current.Span;
            if (Current.Kind != SyntaxKind.EndOfFileToken)
            {
                NextRawToken();
            }

            return new LiteralExpressionSyntax(new SyntaxToken(SyntaxKind.NumberToken, _source, span, 0L), 0L);
        }

        _expressionDepth++;
        try
        {
            return ParseExpressionCore(parentPrecedence);
        }
        finally
        {
            _expressionDepth--;
        }
    }

    private ExpressionSyntax ParseExpressionCore(int parentPrecedence)
    {
        ExpressionSyntax left;
        var unaryPrecedence = SyntaxFacts.GetUnaryPrecedence(Current.Kind);
        if (unaryPrecedence != 0 && unaryPrecedence >= parentPrecedence)
        {
            var operatorToken = NextToken();
            var operand = ParseExpression(unaryPrecedence);
            left = new UnaryExpressionSyntax(operatorToken, operand);
        }
        else
        {
            left = ParsePrimaryExpression();
        }

        while (true)
        {
            var precedence = SyntaxFacts.GetBinaryPrecedence(Current.Kind);
            if (precedence == 0 || precedence <= parentPrecedence)
            {
                break;
            }

            var operatorToken = NextToken();
            var right = ParseExpression(precedence);
            left = new BinaryExpressionSyntax(left, operatorToken, right);
        }

        return left;
    }

    private LexedToken SkipDeepTokenGroup(SyntaxKind expectedClose)
    {
        var depth = 1;
        while (Current.Kind != SyntaxKind.EndOfFileToken)
        {
            var token = NextRawToken();
            if (TryGetCloseKind(token.Kind, out _))
            {
                depth++;
            }
            else if (IsClosingToken(token.Kind) && --depth == 0)
            {
                return token.Kind == expectedClose
                    ? token
                    : new LexedToken(expectedClose, token.Span);
            }
        }

        return new LexedToken(expectedClose, new TextSpan(Current.Span.Start, 0));
    }

    private ExpressionSyntax ParsePrimaryExpression()
    {
        var expression = ParseAtomExpression();
        while (Current.Kind == SyntaxKind.DotToken)
        {
            var dot = NextToken();
            var member = MatchToken(SyntaxKind.IdentifierToken);
            expression = new MemberAccessExpressionSyntax(expression, dot, member);
        }

        return expression;
    }

    private ExpressionSyntax ParseAtomExpression()
    {
        switch (Current.Kind)
        {
            case SyntaxKind.AtParenthesisToken:
                return ParseArrayExpression();
            case SyntaxKind.AtBraceToken:
                return ParseHashtableExpression();
            case SyntaxKind.OpenParenthesisToken:
                var open = NextToken();
                var expression = ParseExpression();
                var close = MatchToken(SyntaxKind.CloseParenthesisToken);
                return new ParenthesizedExpressionSyntax(open, expression, close);
            case SyntaxKind.TrueKeyword:
                return new LiteralExpressionSyntax(NextToken(), true);
            case SyntaxKind.FalseKeyword:
                return new LiteralExpressionSyntax(NextToken(), false);
            case SyntaxKind.NullKeyword:
                return new LiteralExpressionSyntax(NextToken(), null);
            case SyntaxKind.NumberToken:
                var literal = NextToken();
                return new LiteralExpressionSyntax(literal, literal.Value);
            case SyntaxKind.StringToken:
                var stringLiteral = NextToken();
                return new LiteralExpressionSyntax(stringLiteral, DecodeStringLiteral(stringLiteral));
            case SyntaxKind.VariableToken:
                return new VariableExpressionSyntax(NextToken());
            case SyntaxKind.IdentifierToken:
                return ParseCommandExpression();
            default:
                var missing = MatchToken(SyntaxKind.NumberToken);
                return new LiteralExpressionSyntax(missing, 0L);
        }
    }

    private ArrayExpressionSyntax ParseArrayExpression()
    {
        var open = MatchToken(SyntaxKind.AtParenthesisToken);
        var elements = new List<ExpressionSyntax>();
        SkipSeparators();
        while (Current.Kind is not (SyntaxKind.CloseParenthesisToken or SyntaxKind.EndOfFileToken))
        {
            elements.Add(ParseExpression());
            if (Current.Kind == SyntaxKind.CommaToken)
            {
                NextRawToken();
            }
            else if (Current.Kind == SyntaxKind.PipeToken)
            {
                _ = ParseStructuralElements(
                    stopAtStatementTerminator: false,
                    closeKind: SyntaxKind.CloseParenthesisToken);
            }
            else if (!IsSeparator(Current.Kind) && Current.Kind != SyntaxKind.CloseParenthesisToken)
            {
                _diagnostics.Report(Current.Span, "Expected an array element separator.");
                NextRawToken();
            }

            SkipSeparators();
        }

        return new ArrayExpressionSyntax(open, elements, MatchToken(SyntaxKind.CloseParenthesisToken));
    }

    private HashtableExpressionSyntax ParseHashtableExpression()
    {
        var open = MatchToken(SyntaxKind.AtBraceToken);
        var entries = new List<HashtableEntrySyntax>();
        SkipSeparators();
        while (Current.Kind is not (SyntaxKind.CloseBraceToken or SyntaxKind.EndOfFileToken))
        {
            var key = Current.Kind is SyntaxKind.IdentifierToken or SyntaxKind.StringToken
                ? NextToken()
                : MatchToken(SyntaxKind.IdentifierToken);
            var equals = MatchToken(SyntaxKind.EqualsToken);
            var value = ParseExpression();
            entries.Add(new HashtableEntrySyntax(key, equals, value));

            if (Current.Kind == SyntaxKind.SemicolonToken)
            {
                NextRawToken();
            }
            else if (!IsSeparator(Current.Kind) && Current.Kind != SyntaxKind.CloseBraceToken)
            {
                _diagnostics.Report(Current.Span, "Expected a hashtable entry separator.");
                NextRawToken();
            }

            SkipSeparators();
        }

        return new HashtableExpressionSyntax(open, entries, MatchToken(SyntaxKind.CloseBraceToken));
    }

    private CommandExpressionSyntax ParseCommandExpression()
    {
        var command = MatchToken(SyntaxKind.IdentifierToken);
        var arguments = new List<ExpressionSyntax>();
        while (CanStartCommandArgument(Current.Kind))
        {
            arguments.Add(ParseCommandArgument());
        }

        return new CommandExpressionSyntax(command, arguments);
    }

    private ExpressionSyntax ParseCommandArgument()
    {
        if (Current.Kind is SyntaxKind.IdentifierToken or SyntaxKind.ParameterToken)
        {
            return new NameExpressionSyntax(NextToken());
        }

        return ParsePrimaryExpression();
    }

    private SyntaxToken MatchToken(SyntaxKind kind)
    {
        if (Current.Kind == kind)
        {
            return NextToken();
        }

        _diagnostics.Report(Current.Span, $"Expected {kind}, found {Current.Kind}.");
        return new SyntaxToken(kind, _source, new TextSpan(Current.Span.Start, 0));
    }

    private SyntaxToken NextToken()
    {
        return Materialize(NextRawToken());
    }

    private LexedToken MatchRawToken(SyntaxKind kind)
    {
        if (Current.Kind == kind)
        {
            return NextRawToken();
        }

        _diagnostics.Report(Current.Span, $"Expected {kind}, found {Current.Kind}.");
        return new LexedToken(kind, new TextSpan(Current.Span.Start, 0));
    }

    private LexedToken NextRawToken()
    {
        var current = Current;
        _position++;
        return current;
    }

    private SyntaxToken Materialize(LexedToken token)
    {
        object? value = token.Kind == SyntaxKind.NumberToken ? token.IntegerValue : null;
        return new SyntaxToken(token.Kind, _source, token.Span, value);
    }

    private void SkipSeparators()
    {
        while (IsSeparator(Current.Kind))
        {
            NextRawToken();
        }
    }

    private static bool IsSeparator(SyntaxKind kind) =>
        kind is SyntaxKind.NewLineToken or SyntaxKind.SemicolonToken;

    private static string DecodeStringLiteral(SyntaxToken token)
    {
        var text = token.Source.AsUtf8Span(token.Span);
        if (text.Length < 2)
        {
            return string.Empty;
        }

        // Escape processing belongs in the eventual expandable-string parser.
        // The simple-expression path only needs the unquoted scalar value.
        return System.Text.Encoding.UTF8.GetString(text[1..^1]);
    }

    private bool IsSimpleExpressionStatement(int offset)
    {
        var depth = 0;
        for (var index = _position + offset; index < _tokenCount; index++)
        {
            var kind = _tokens[index].Kind;
            if (depth == 0 && (IsSeparator(kind) || kind is SyntaxKind.EndOfFileToken or SyntaxKind.CloseBraceToken))
            {
                return index > _position + offset;
            }

            if (kind == SyntaxKind.OpenParenthesisToken)
            {
                depth++;
                continue;
            }

            if (kind == SyntaxKind.CloseParenthesisToken)
            {
                if (--depth < 0)
                {
                    return false;
                }

                continue;
            }

            if (kind is not (
                SyntaxKind.NumberToken or SyntaxKind.StringToken or SyntaxKind.VariableToken or
                SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword or
                SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.StarToken or
                SyntaxKind.SlashToken or SyntaxKind.OpenParenthesisToken or SyntaxKind.CloseParenthesisToken))
            {
                return false;
            }
        }

        return false;
    }

    private bool IsCommandExpressionStatement(int offset)
    {
        var firstKind = Peek(offset).Kind;
        if (firstKind is not (SyntaxKind.IdentifierToken or SyntaxKind.OpenParenthesisToken))
        {
            return false;
        }

        var depth = 0;
        for (var index = _position + offset; index < _tokenCount; index++)
        {
            var kind = _tokens[index].Kind;
            if (depth == 0 && (IsSeparator(kind) || kind is SyntaxKind.EndOfFileToken or SyntaxKind.CloseBraceToken))
            {
                return index > _position + offset;
            }

            if (kind == SyntaxKind.OpenParenthesisToken)
            {
                depth++;
            }
            else if (kind == SyntaxKind.CloseParenthesisToken)
            {
                if (--depth < 0)
                {
                    return false;
                }
            }
            else if (kind is not (
                SyntaxKind.IdentifierToken or SyntaxKind.VariableToken or SyntaxKind.StringToken or
                SyntaxKind.NumberToken or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or
                SyntaxKind.NullKeyword or SyntaxKind.DotToken))
            {
                return false;
            }
        }

        return false;
    }

    private bool IsMemberExpressionStatement()
    {
        if (Current.Kind != SyntaxKind.VariableToken)
        {
            return false;
        }

        var offset = 1;
        var hasMember = false;
        while (Peek(offset).Kind == SyntaxKind.DotToken && Peek(offset + 1).Kind == SyntaxKind.IdentifierToken)
        {
            hasMember = true;
            offset += 2;
        }

        return hasMember && (IsSeparator(Peek(offset).Kind) ||
            Peek(offset).Kind is SyntaxKind.EndOfFileToken or SyntaxKind.CloseBraceToken);
    }

    private static bool CanStartCommandArgument(SyntaxKind kind) => kind is
        SyntaxKind.IdentifierToken or SyntaxKind.ParameterToken or SyntaxKind.VariableToken or SyntaxKind.StringToken or
        SyntaxKind.NumberToken or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or
        SyntaxKind.NullKeyword or SyntaxKind.OpenParenthesisToken or SyntaxKind.AtParenthesisToken or
        SyntaxKind.AtBraceToken;

    private static bool TryGetCloseKind(SyntaxKind openKind, out SyntaxKind closeKind)
    {
        closeKind = openKind switch
        {
            SyntaxKind.OpenParenthesisToken or SyntaxKind.AtParenthesisToken => SyntaxKind.CloseParenthesisToken,
            SyntaxKind.OpenBracketToken => SyntaxKind.CloseBracketToken,
            SyntaxKind.OpenBraceToken or SyntaxKind.AtBraceToken => SyntaxKind.CloseBraceToken,
            _ => SyntaxKind.BadToken,
        };
        return closeKind != SyntaxKind.BadToken;
    }

    private static bool IsClosingToken(SyntaxKind kind) => kind is
        SyntaxKind.CloseParenthesisToken or SyntaxKind.CloseBracketToken or SyntaxKind.CloseBraceToken;

    private static bool IsCompoundStart(SyntaxKind kind) => kind is
        SyntaxKind.FunctionKeyword or SyntaxKind.IfKeyword or SyntaxKind.ForEachKeyword or
        SyntaxKind.ForKeyword or SyntaxKind.WhileKeyword or SyntaxKind.DoKeyword or
        SyntaxKind.SwitchKeyword or SyntaxKind.TryKeyword;

    private static bool CanHaveContinuation(SyntaxKind leadingKind) => leadingKind is
        SyntaxKind.IfKeyword or SyntaxKind.TryKeyword or SyntaxKind.DoKeyword;

    private static bool IsContinuation(SyntaxKind leadingKind, SyntaxKind candidate) => leadingKind switch
    {
        SyntaxKind.IfKeyword => candidate is SyntaxKind.ElseIfKeyword or SyntaxKind.ElseKeyword,
        SyntaxKind.TryKeyword => candidate is SyntaxKind.CatchKeyword or SyntaxKind.FinallyKeyword,
        SyntaxKind.DoKeyword => candidate == SyntaxKind.WhileKeyword,
        _ => false,
    };

    private string GetText(LexedToken token) => _source.GetText(token.Span);

    private void AppendGroup(
        ref int first,
        ref int last,
        int group)
    {
        if (last == GreenNodeArena.None)
        {
            first = group;
        }
        else
        {
            _arena.SetNextSibling(last, group);
        }

        last = group;
    }

    private void AppendGroups(
        ref int first,
        ref int last,
        int appendedFirst,
        int appendedLast)
    {
        if (appendedFirst == GreenNodeArena.None)
        {
            return;
        }

        if (last == GreenNodeArena.None)
        {
            first = appendedFirst;
        }
        else
        {
            _arena.SetNextSibling(last, appendedFirst);
        }

        last = appendedLast;
    }

    public void Dispose() =>
        System.Buffers.ArrayPool<LexedToken>.Shared.Return(_tokens, clearArray: false);

    private TextSpan GetGroupSpan(int index)
    {
        var group = _arena.Get(index);
        return TextSpan.FromBounds(group.OpenSpan.Start, group.CloseSpan.End);
    }

    private readonly record struct StructuralElements(
        TextSpan Span,
        int FirstGroup,
        int LastGroup);
}
