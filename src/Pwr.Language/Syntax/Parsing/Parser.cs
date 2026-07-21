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
        var statements = ParseStatementList(closeKind: null);
        return new CompilationUnitSyntax(statements, MatchToken(SyntaxKind.EndOfFileToken));
    }

    private List<StatementSyntax> ParseStatementList(SyntaxKind? closeKind)
    {
        var statements = new List<StatementSyntax>();
        SkipSeparators();
        while (Current.Kind != SyntaxKind.EndOfFileToken && Current.Kind != closeKind)
        {
            var startPosition = _position;
            var statement = ParseStatement();
            statements.Add(statement);
            if (startPosition == _position)
            {
                NextRawToken();
            }

            if (statement is not ParamBlockSyntax &&
                !(statement is NamedBlockStatementSyntax && IsNamedBlockKeyword(Current.Kind)) &&
                !IsSeparator(Current.Kind) && Current.Kind != SyntaxKind.EndOfFileToken && Current.Kind != closeKind)
            {
                _diagnostics.Report(Current.Span, $"Expected a statement separator, found '{GetText(Current)}'.");
                NextRawToken();
            }

            SkipSeparators();
        }

        return statements;
    }

    private StatementSyntax ParseStatement()
    {
        if (Current.Kind == SyntaxKind.ColonToken && Peek(1).Kind == SyntaxKind.IdentifierToken)
        {
            var colon = NextToken();
            var label = NextToken();
            return new LabeledStatementSyntax(colon, label, ParseStatement());
        }

        if (Current.Kind == SyntaxKind.OpenBracketToken && LooksLikeAttribute())
        {
            return new AttributeStatementSyntax(ParseAttribute());
        }

        if (Current.Kind is SyntaxKind.FunctionKeyword or SyntaxKind.FilterKeyword or SyntaxKind.WorkflowKeyword)
        {
            return ParseFunctionDeclaration();
        }

        if (Current.Kind == SyntaxKind.UsingKeyword)
        {
            return ParseUsingStatement();
        }

        if (Current.Kind is SyntaxKind.BeginKeyword or SyntaxKind.ProcessKeyword or SyntaxKind.EndKeyword or
            SyntaxKind.CleanKeyword or SyntaxKind.DynamicParamKeyword)
        {
            return ParseNamedBlockStatement();
        }

        if (Current.Kind == SyntaxKind.TrapKeyword)
        {
            return ParseTrapStatement();
        }

        if (Current.Kind == SyntaxKind.EnumKeyword)
        {
            return ParseEnumDeclaration();
        }

        if (Current.Kind == SyntaxKind.ParamKeyword)
        {
            return ParseParamBlock();
        }

        if (Current.Kind == SyntaxKind.ReturnKeyword)
        {
            return ParseReturnStatement();
        }

        if (Current.Kind == SyntaxKind.ThrowKeyword)
        {
            return ParseTerminationStatement(isThrow: true);
        }

        if (Current.Kind == SyntaxKind.ExitKeyword)
        {
            return ParseTerminationStatement(isThrow: false);
        }

        if (Current.Kind == SyntaxKind.TryKeyword)
        {
            return ParseTryStatement();
        }

        if (Current.Kind == SyntaxKind.IfKeyword)
        {
            return ParseIfStatement();
        }

        if (Current.Kind == SyntaxKind.WhileKeyword)
        {
            return ParseWhileStatement();
        }

        if (Current.Kind == SyntaxKind.ForEachKeyword)
        {
            return ParseForEachStatement();
        }

        if (Current.Kind == SyntaxKind.ForKeyword) return ParseForStatement();
        if (Current.Kind == SyntaxKind.DoKeyword) return ParseDoStatement();
        if (Current.Kind == SyntaxKind.SwitchKeyword) return ParseSwitchStatement();

        if (Current.Kind == SyntaxKind.BreakKeyword &&
            (IsExpressionBoundary(Peek(1).Kind) || Peek(1).Kind == SyntaxKind.IdentifierToken))
        {
            var keyword = NextToken();
            return new BreakStatementSyntax(keyword,
                Current.Kind == SyntaxKind.IdentifierToken ? NextToken() : null);
        }

        if (Current.Kind == SyntaxKind.ContinueKeyword &&
            (IsExpressionBoundary(Peek(1).Kind) || Peek(1).Kind == SyntaxKind.IdentifierToken))
        {
            var keyword = NextToken();
            return new ContinueStatementSyntax(keyword,
                Current.Kind == SyntaxKind.IdentifierToken ? NextToken() : null);
        }

        if (Current.Kind == SyntaxKind.LetKeyword)
        {
            return ParseLetStatement();
        }

        if (Current.Kind == SyntaxKind.VariableToken && IsAssignmentOperator(Peek(1).Kind))
        {
            return ParseAssignmentStatement();
        }

        if (CanStartExpression(Current.Kind))
        {
            return new ExpressionStatementSyntax(ParseExpression());
        }

        return IsCompoundStart(Current.Kind)
            ? ParseCompoundStatement()
            : ParseGenericStatement();
    }

    private ReturnStatementSyntax ParseReturnStatement()
    {
        var returnKeyword = MatchToken(SyntaxKind.ReturnKeyword);
        var expression = IsExpressionBoundary(Current.Kind) ? null : ParseExpression();
        return new ReturnStatementSyntax(returnKeyword, expression);
    }

    private StatementSyntax ParseTerminationStatement(bool isThrow)
    {
        var keyword = NextToken();
        var expression = IsExpressionBoundary(Current.Kind) ? null : ParseExpression();
        return isThrow
            ? new ThrowStatementSyntax(keyword, expression)
            : new ExitStatementSyntax(keyword, expression);
    }

    private TryStatementSyntax ParseTryStatement()
    {
        var keyword = MatchToken(SyntaxKind.TryKeyword);
        SkipSeparators();
        var body = ParseBlockStatement();
        var catches = new List<CatchClauseSyntax>();
        FinallyClauseSyntax? finallyClause = null;
        while (TrySkipToContinuation(SyntaxKind.CatchKeyword))
        {
            var catchKeyword = NextToken();
            var types = new List<TypeConstraintSyntax>();
            while (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                var openBracket = NextToken();
                var nameStart = Current.Span.Start;
                var nameEnd = nameStart;
                while (Current.Kind is not (SyntaxKind.CloseBracketToken or SyntaxKind.EndOfFileToken or
                    SyntaxKind.OpenBraceToken or SyntaxKind.CommaToken))
                {
                    nameEnd = NextRawToken().Span.End;
                }
                var name = new SyntaxToken(SyntaxKind.IdentifierToken, _source,
                    TextSpan.FromBounds(nameStart, nameEnd));
                types.Add(new TypeConstraintSyntax(openBracket, name,
                    MatchToken(SyntaxKind.CloseBracketToken)));
                if (Current.Kind == SyntaxKind.CommaToken) NextRawToken(); else break;
            }
            SkipSeparators();
            catches.Add(new CatchClauseSyntax(catchKeyword, types, ParseBlockStatement()));
        }

        if (TrySkipToContinuation(SyntaxKind.FinallyKeyword))
        {
            var finallyKeyword = NextToken();
            SkipSeparators();
            finallyClause = new FinallyClauseSyntax(finallyKeyword, ParseBlockStatement());
        }

        if (catches.Count == 0 && finallyClause is null)
        {
            _diagnostics.Report(body.CloseBrace.Span, "A try statement requires catch or finally.");
        }
        return new TryStatementSyntax(keyword, body, catches, finallyClause);
    }

    private bool TrySkipToContinuation(SyntaxKind kind)
    {
        var savedPosition = _position;
        SkipSeparators();
        if (Current.Kind == kind) return true;
        _position = savedPosition;
        return false;
    }

    private WhileStatementSyntax ParseWhileStatement()
    {
        var keyword = MatchToken(SyntaxKind.WhileKeyword);
        var openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        var condition = ParseExpression();
        var closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        SkipSeparators();
        return new WhileStatementSyntax(
            keyword,
            openParenthesis,
            condition,
            closeParenthesis,
            ParseBlockStatement());
    }

    private ForStatementSyntax ParseForStatement()
    {
        var keyword = MatchToken(SyntaxKind.ForKeyword);
        var open = MatchToken(SyntaxKind.OpenParenthesisToken);
        var initializer = Current.Kind == SyntaxKind.SemicolonToken ? null : ParseExpression();
        var first = MatchToken(SyntaxKind.SemicolonToken);
        var condition = Current.Kind == SyntaxKind.SemicolonToken ? null : ParseExpression();
        var second = MatchToken(SyntaxKind.SemicolonToken);
        var iterator = Current.Kind == SyntaxKind.CloseParenthesisToken ? null : ParseExpression();
        var close = MatchToken(SyntaxKind.CloseParenthesisToken);
        SkipSeparators();
        return new ForStatementSyntax(keyword, open, initializer, first, condition, second, iterator, close,
            ParseBlockStatement());
    }

    private DoStatementSyntax ParseDoStatement()
    {
        var keyword = MatchToken(SyntaxKind.DoKeyword);
        SkipSeparators();
        var body = ParseBlockStatement();
        SkipSeparators();
        var conditionKeyword = Current.Kind is SyntaxKind.WhileKeyword or SyntaxKind.UntilKeyword
            ? NextToken() : MatchToken(SyntaxKind.WhileKeyword);
        var open = MatchToken(SyntaxKind.OpenParenthesisToken);
        var condition = ParseExpression();
        var close = MatchToken(SyntaxKind.CloseParenthesisToken);
        return new DoStatementSyntax(keyword, body, conditionKeyword, open, condition, close);
    }

    private SwitchStatementSyntax ParseSwitchStatement()
    {
        var keyword = MatchToken(SyntaxKind.SwitchKeyword);
        var parameters = new List<SyntaxToken>();
        while (Current.Kind == SyntaxKind.ParameterToken) parameters.Add(NextToken());
        var openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        var condition = ParseCommaExpression();
        var closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        SkipSeparators();
        var openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var clauses = new List<SwitchClauseSyntax>();
        SkipSeparators();
        while (Current.Kind is not (SyntaxKind.CloseBraceToken or SyntaxKind.EndOfFileToken))
        {
            SyntaxToken? defaultKeyword = null;
            ExpressionSyntax? label = null;
            if (Current.Kind == SyntaxKind.DefaultKeyword) defaultKeyword = NextToken();
            else label = ParseExpression();
            SkipSeparators();
            clauses.Add(new SwitchClauseSyntax(label, defaultKeyword, ParseBlockStatement()));
            SkipSeparators();
        }
        return new SwitchStatementSyntax(keyword, parameters, openParenthesis, condition, closeParenthesis,
            openBrace, clauses, MatchToken(SyntaxKind.CloseBraceToken));
    }

    private ForEachStatementSyntax ParseForEachStatement()
    {
        var keyword = MatchToken(SyntaxKind.ForEachKeyword);
        var openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        var variable = MatchToken(SyntaxKind.VariableToken);
        var inKeyword = MatchToken(SyntaxKind.InKeyword);
        var collection = ParseExpression();
        var closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        SkipSeparators();
        return new ForEachStatementSyntax(
            keyword,
            openParenthesis,
            variable,
            inKeyword,
            collection,
            closeParenthesis,
            ParseBlockStatement());
    }

    private IfStatementSyntax ParseIfStatement()
    {
        var clauses = new List<IfClauseSyntax> { ParseIfClause(SyntaxKind.IfKeyword) };
        while (TrySkipToIfContinuation(SyntaxKind.ElseIfKeyword))
        {
            clauses.Add(ParseIfClause(SyntaxKind.ElseIfKeyword));
        }

        ElseClauseSyntax? elseClause = null;
        if (TrySkipToIfContinuation(SyntaxKind.ElseKeyword))
        {
            var elseKeyword = NextToken();
            SkipSeparators();
            elseClause = new ElseClauseSyntax(elseKeyword, ParseBlockStatement());
        }

        return new IfStatementSyntax(clauses, elseClause);
    }

    private bool TrySkipToIfContinuation(SyntaxKind kind)
    {
        var savedPosition = _position;
        SkipSeparators();
        if (Current.Kind == kind)
        {
            return true;
        }

        _position = savedPosition;
        return false;
    }

    private IfClauseSyntax ParseIfClause(SyntaxKind keywordKind)
    {
        var keyword = MatchToken(keywordKind);
        var openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        var condition = ParseExpression();
        var closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        SkipSeparators();
        var body = ParseBlockStatement();
        return new IfClauseSyntax(keyword, openParenthesis, condition, closeParenthesis, body);
    }

    private FunctionDeclarationSyntax ParseFunctionDeclaration()
    {
        var functionKeyword = NextToken();
        var name = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken? openParenthesis = null;
        SyntaxToken? closeParenthesis = null;
        var parameters = new List<ParameterSyntax>();
        if (Current.Kind == SyntaxKind.OpenParenthesisToken)
        {
            openParenthesis = NextToken();
            parameters.AddRange(ParseParameters(SyntaxKind.OpenBraceToken));
            closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        }

        SkipSeparators();
        var body = ParseBlockStatement();
        return new FunctionDeclarationSyntax(
            functionKeyword,
            name,
            openParenthesis,
            parameters,
            closeParenthesis,
            body);
    }

    private UsingStatementSyntax ParseUsingStatement()
    {
        var keyword = MatchToken(SyntaxKind.UsingKeyword);
        SyntaxToken? directiveKind = null;
        if (Current.Kind is SyntaxKind.NamespaceKeyword or SyntaxKind.ModuleKeyword or SyntaxKind.AssemblyKeyword)
        {
            directiveKind = NextToken();
        }

        var start = Current.Span.Start;
        var end = start;
        while (!IsExpressionBoundary(Current.Kind))
        {
            end = NextRawToken().Span.End;
        }
        if (end == start)
        {
            _diagnostics.Report(Current.Span, "A using directive requires a name or path.");
        }
        var name = new SyntaxToken(SyntaxKind.IdentifierToken, _source, TextSpan.FromBounds(start, end));
        return new UsingStatementSyntax(keyword, directiveKind, name);
    }

    private NamedBlockStatementSyntax ParseNamedBlockStatement()
    {
        var keyword = NextToken();
        SkipSeparators();
        return new NamedBlockStatementSyntax(keyword, ParseBlockStatement());
    }

    private TrapStatementSyntax ParseTrapStatement()
    {
        var keyword = MatchToken(SyntaxKind.TrapKeyword);
        TypeConstraintSyntax? typeConstraint = null;
        if (Current.Kind == SyntaxKind.OpenBracketToken)
        {
            var open = NextToken();
            var start = Current.Span.Start;
            var end = start;
            while (Current.Kind is not (SyntaxKind.CloseBracketToken or SyntaxKind.EndOfFileToken) &&
                !IsSeparator(Current.Kind))
            {
                end = NextRawToken().Span.End;
            }
            var name = new SyntaxToken(SyntaxKind.IdentifierToken, _source, TextSpan.FromBounds(start, end));
            typeConstraint = new TypeConstraintSyntax(open, name, MatchToken(SyntaxKind.CloseBracketToken));
        }
        SkipSeparators();
        return new TrapStatementSyntax(keyword, typeConstraint, ParseBlockStatement());
    }

    private EnumDeclarationSyntax ParseEnumDeclaration()
    {
        var keyword = MatchToken(SyntaxKind.EnumKeyword);
        var name = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken? colon = null;
        SyntaxToken? underlyingType = null;
        if (Current.Kind == SyntaxKind.ColonToken)
        {
            colon = NextToken();
            underlyingType = MatchToken(SyntaxKind.IdentifierToken);
        }
        SkipSeparators();
        var openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var members = new List<EnumMemberSyntax>();
        SkipSeparators();
        while (Current.Kind is not (SyntaxKind.CloseBraceToken or SyntaxKind.EndOfFileToken))
        {
            var memberName = MatchToken(SyntaxKind.IdentifierToken);
            SyntaxToken? equals = null;
            ExpressionSyntax? value = null;
            if (Current.Kind == SyntaxKind.EqualsToken)
            {
                equals = NextToken();
                value = ParseExpression();
            }
            members.Add(new EnumMemberSyntax(memberName, equals, value));
            if (Current.Kind == SyntaxKind.CommaToken) NextRawToken();
            else if (!IsSeparator(Current.Kind) && Current.Kind != SyntaxKind.CloseBraceToken)
                _diagnostics.Report(Current.Span, "Expected a separator between enum members.");
            SkipSeparators();
        }
        return new EnumDeclarationSyntax(keyword, name, colon, underlyingType, openBrace, members,
            MatchToken(SyntaxKind.CloseBraceToken));
    }

    private ParamBlockSyntax ParseParamBlock()
    {
        var paramKeyword = MatchToken(SyntaxKind.ParamKeyword);
        var openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        var parameters = ParseParameters(SyntaxKind.CloseBraceToken);
        var closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        return new ParamBlockSyntax(paramKeyword, openParenthesis, parameters, closeParenthesis);
    }

    private List<ParameterSyntax> ParseParameters(SyntaxKind recoveryKind)
    {
        var parameters = new List<ParameterSyntax>();
        SkipSeparators();
        while (Current.Kind is not (SyntaxKind.CloseParenthesisToken or SyntaxKind.EndOfFileToken) &&
            Current.Kind != recoveryKind)
        {
            var startPosition = _position;
            parameters.Add(ParseParameter());
            if (_position == startPosition)
            {
                NextRawToken();
            }

            if (Current.Kind == SyntaxKind.CommaToken)
            {
                NextRawToken();
            }
            else if (!IsSeparator(Current.Kind) &&
                Current.Kind is not (SyntaxKind.CloseParenthesisToken or SyntaxKind.EndOfFileToken) &&
                Current.Kind != recoveryKind)
            {
                _diagnostics.Report(Current.Span, "Expected ',' between parameters.");
            }

            SkipSeparators();
        }

        return parameters;
    }

    private ParameterSyntax ParseParameter()
    {
        var attributes = new List<AttributeSyntax>();
        while (Current.Kind == SyntaxKind.OpenBracketToken && LooksLikeAttribute())
        {
            attributes.Add(ParseAttribute());
            SkipSeparators();
        }
        TypeConstraintSyntax? typeConstraint = null;
        if (Current.Kind == SyntaxKind.OpenBracketToken)
        {
            var openBracket = NextToken();
            var typeStart = Current.Span.Start;
            var typeEnd = typeStart;
            var nestedDepth = 0;
            while (Current.Kind != SyntaxKind.EndOfFileToken)
            {
                if (Current.Kind == SyntaxKind.CloseBracketToken && nestedDepth == 0)
                {
                    break;
                }

                if (nestedDepth == 0 && Current.Kind is
                    SyntaxKind.VariableToken or SyntaxKind.CommaToken or SyntaxKind.NewLineToken or
                    SyntaxKind.CloseParenthesisToken or SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken)
                {
                    break;
                }

                var token = NextRawToken();
                if (token.Kind == SyntaxKind.OpenBracketToken)
                {
                    nestedDepth++;
                }
                else if (token.Kind == SyntaxKind.CloseBracketToken)
                {
                    nestedDepth--;
                }

                typeEnd = token.Span.End;
            }

            var typeName = new SyntaxToken(
                SyntaxKind.IdentifierToken,
                _source,
                TextSpan.FromBounds(typeStart, typeEnd));
            var closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
            typeConstraint = new TypeConstraintSyntax(openBracket, typeName, closeBracket);
        }

        var variable = MatchToken(SyntaxKind.VariableToken);
        SyntaxToken? equalsToken = null;
        ExpressionSyntax? defaultValue = null;
        if (Current.Kind == SyntaxKind.EqualsToken)
        {
            equalsToken = NextToken();
            defaultValue = IsExpressionBoundary(Current.Kind)
                ? new MissingExpressionSyntax(new TextSpan(Current.Span.Start, 0))
                : ParseExpression();
        }
        return new ParameterSyntax(attributes, typeConstraint, variable, equalsToken, defaultValue);
    }

    private bool LooksLikeAttribute()
    {
        var nested = 0;
        for (var offset = 1; ; offset++)
        {
            var kind = Peek(offset).Kind;
            if (kind == SyntaxKind.EndOfFileToken || IsSeparator(kind)) return false;
            if (kind == SyntaxKind.OpenParenthesisToken && nested == 0) return true;
            if (kind == SyntaxKind.OpenBracketToken) nested++;
            else if (kind == SyntaxKind.CloseBracketToken)
            {
                if (nested == 0) return false;
                nested--;
            }
        }
    }

    private AttributeSyntax ParseAttribute()
    {
        var openBracket = MatchToken(SyntaxKind.OpenBracketToken);
        var nameStart = Current.Span.Start;
        var nameEnd = nameStart;
        while (Current.Kind is not (SyntaxKind.OpenParenthesisToken or SyntaxKind.CloseBracketToken or
            SyntaxKind.EndOfFileToken) && !IsSeparator(Current.Kind))
        {
            nameEnd = NextRawToken().Span.End;
        }
        var name = new SyntaxToken(SyntaxKind.IdentifierToken, _source,
            TextSpan.FromBounds(nameStart, nameEnd));
        SyntaxToken? openParenthesis = null;
        SyntaxToken? closeParenthesis = null;
        var arguments = new List<ExpressionSyntax>();
        if (Current.Kind == SyntaxKind.OpenParenthesisToken)
        {
            openParenthesis = NextToken();
            while (Current.Kind is not (SyntaxKind.CloseParenthesisToken or SyntaxKind.CloseBracketToken or
                SyntaxKind.EndOfFileToken))
            {
                arguments.Add(ParseExpression());
                if (Current.Kind == SyntaxKind.CommaToken) NextRawToken(); else break;
            }
            closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        }
        return new AttributeSyntax(openBracket, name, openParenthesis, arguments, closeParenthesis,
            MatchToken(SyntaxKind.CloseBracketToken));
    }

    private BlockStatementSyntax ParseBlockStatement()
    {
        var hasOpenBrace = Current.Kind == SyntaxKind.OpenBraceToken;
        var openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        if (!hasOpenBrace)
        {
            var missingClose = new SyntaxToken(
                SyntaxKind.CloseBraceToken,
                _source,
                new TextSpan(openBrace.Span.End, 0));
            return new BlockStatementSyntax(openBrace, [], missingClose);
        }

        var statements = ParseStatementList(SyntaxKind.CloseBraceToken);
        var closeBrace = MatchToken(SyntaxKind.CloseBraceToken);
        return new BlockStatementSyntax(openBrace, statements, closeBrace);
    }

    private GenericStatementSyntax ParseGenericStatement()
    {
        var elements = ParseStructuralElements(
            stopAtStatementTerminator: true,
            closeKind: SyntaxKind.CloseBraceToken);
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
        var equals = NextToken();
        var expression = ParseExpression();
        return new AssignmentStatementSyntax(variable, equals, expression);
    }

    private ExpressionSyntax ParseExpression(int parentPrecedence = 0)
    {
        if (IsExpressionBoundary(Current.Kind))
        {
            _diagnostics.Report(Current.Span, "Expected an expression.");
            return new MissingExpressionSyntax(new TextSpan(Current.Span.Start, 0));
        }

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
            if (operatorToken.Kind == SyntaxKind.FormatToken && Current.Kind == SyntaxKind.CommaToken)
            {
                var elements = new List<ExpressionSyntax> { right };
                var commas = new List<SyntaxToken>();
                while (Current.Kind == SyntaxKind.CommaToken)
                {
                    commas.Add(NextToken());
                    elements.Add(ParseExpression(precedence));
                }
                right = new CommaExpressionSyntax(elements, commas);
            }
            left = new BinaryExpressionSyntax(left, operatorToken, right);
        }

        if (parentPrecedence == 0 && IsAssignmentOperator(Current.Kind))
        {
            var operatorToken = NextToken();
            left = new AssignmentExpressionSyntax(left, operatorToken, ParseExpression());
        }

        if (parentPrecedence == 0 && Current.Kind == SyntaxKind.PipeToken)
        {
            var elements = new List<ExpressionSyntax> { left };
            var pipes = new List<SyntaxToken>();
            while (Current.Kind == SyntaxKind.PipeToken)
            {
                pipes.Add(NextToken());
                var stage = ParseExpressionCore(0);
                if (stage is PipelineExpressionSyntax nested)
                {
                    elements.AddRange(nested.Elements);
                    pipes.AddRange(nested.PipeTokens);
                }
                else
                {
                    elements.Add(stage);
                }
            }
            left = new PipelineExpressionSyntax(elements, pipes);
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
        while (true)
        {
            if (Current.Kind == SyntaxKind.DotToken)
            {
                var dot = NextToken();
                expression = new MemberAccessExpressionSyntax(
                    expression, dot, MatchToken(SyntaxKind.IdentifierToken));
            }
            else if (Current.Kind == SyntaxKind.ColonColonToken)
            {
                var separator = NextToken();
                expression = new StaticMemberAccessExpressionSyntax(
                    expression, separator, MatchToken(SyntaxKind.IdentifierToken));
            }
            else if (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                var open = NextToken();
                var index = ParseExpression();
                expression = new IndexExpressionSyntax(
                    expression, open, index, MatchToken(SyntaxKind.CloseBracketToken));
            }
            else if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                var open = NextToken();
                var arguments = new List<ExpressionSyntax>();
                while (Current.Kind is not (SyntaxKind.CloseParenthesisToken or SyntaxKind.EndOfFileToken))
                {
                    arguments.Add(ParseExpression());
                    if (Current.Kind == SyntaxKind.CommaToken) NextRawToken(); else break;
                }
                expression = new InvocationExpressionSyntax(
                    expression, open, arguments, MatchToken(SyntaxKind.CloseParenthesisToken));
            }
            else
            {
                break;
            }
        }

        if (Current.Kind is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
        {
            expression = new PostfixUnaryExpressionSyntax(expression, NextToken());
        }

        return expression;
    }

    private ExpressionSyntax ParseAtomExpression()
    {
        switch (Current.Kind)
        {
            case SyntaxKind.AmpersandToken:
            case SyntaxKind.DotToken:
                return ParseInvocationOperatorExpression();
            case SyntaxKind.OpenBracketToken:
                var type = ParseTypeExpression();
                return CanStartExpression(Current.Kind)
                    ? new CastExpressionSyntax(type, ParseExpression(SyntaxFacts.GetUnaryPrecedence(SyntaxKind.NotToken)))
                    : type;
            case SyntaxKind.OpenBraceToken:
                return new ScriptBlockExpressionSyntax(ParseBlockStatement());
            case SyntaxKind.AtParenthesisToken:
                return ParseArrayExpression();
            case SyntaxKind.AtBraceToken:
                return ParseHashtableExpression();
            case SyntaxKind.OpenParenthesisToken:
                var open = NextToken();
                var expression = ParseCommaExpression();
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

    private ExpressionSyntax ParseCommaExpression()
    {
        var expression = ParseExpression();
        if (Current.Kind != SyntaxKind.CommaToken)
        {
            return expression;
        }

        var elements = new List<ExpressionSyntax> { expression };
        var commas = new List<SyntaxToken>();
        while (Current.Kind == SyntaxKind.CommaToken)
        {
            commas.Add(NextToken());
            var startPosition = _position;
            elements.Add(ParseExpression());
            if (_position == startPosition)
            {
                break;
            }
        }

        return new CommaExpressionSyntax(elements, commas);
    }

    private InvocationOperatorExpressionSyntax ParseInvocationOperatorExpression()
    {
        var operatorToken = NextToken();
        var command = ParsePrimaryExpression();
        var arguments = new List<ExpressionSyntax>();
        while (CanStartCommandArgument(Current.Kind)) arguments.Add(ParseCommandArgument());
        return new InvocationOperatorExpressionSyntax(operatorToken, command, arguments);
    }

    private TypeExpressionSyntax ParseTypeExpression()
    {
        var open = MatchToken(SyntaxKind.OpenBracketToken);
        var start = Current.Span.Start;
        var end = start;
        var nested = 0;
        while (Current.Kind != SyntaxKind.EndOfFileToken)
        {
            if (Current.Kind == SyntaxKind.CloseBracketToken && nested == 0) break;
            if (Current.Kind == SyntaxKind.OpenBracketToken) nested++;
            else if (Current.Kind == SyntaxKind.CloseBracketToken) nested--;
            if (nested == 0 && Current.Kind is SyntaxKind.NewLineToken or SyntaxKind.OpenBraceToken) break;
            end = NextRawToken().Span.End;
        }
        var name = new SyntaxToken(SyntaxKind.IdentifierToken, _source, TextSpan.FromBounds(start, end));
        return new TypeExpressionSyntax(open, name, MatchToken(SyntaxKind.CloseBracketToken));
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
        if (Current.Kind == SyntaxKind.MinusMinusToken && Peek(1).Kind == SyntaxKind.IdentifierToken)
        {
            var start = NextToken().Span.Start;
            var name = NextToken();
            return new NameExpressionSyntax(new SyntaxToken(
                SyntaxKind.IdentifierToken,
                _source,
                TextSpan.FromBounds(start, name.Span.End)));
        }

        if (Current.Kind == SyntaxKind.IdentifierToken)
        {
            var first = NextToken();
            var end = first.Span.End;
            while (Current.Kind == SyntaxKind.DotToken && Peek(1).Kind == SyntaxKind.IdentifierToken)
            {
                NextRawToken();
                end = NextRawToken().Span.End;
            }

            return new NameExpressionSyntax(new SyntaxToken(
                SyntaxKind.IdentifierToken,
                _source,
                TextSpan.FromBounds(first.Span.Start, end)));
        }

        if (Current.Kind == SyntaxKind.ParameterToken)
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

    private static bool IsAssignmentOperator(SyntaxKind kind) => kind is
        SyntaxKind.EqualsToken or SyntaxKind.PlusEqualsToken or SyntaxKind.MinusEqualsToken or
        SyntaxKind.StarEqualsToken or SyntaxKind.SlashEqualsToken;

    private static bool CanStartExpression(SyntaxKind kind) => kind is
        SyntaxKind.NumberToken or SyntaxKind.StringToken or SyntaxKind.VariableToken or
        SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword or
        SyntaxKind.IdentifierToken or SyntaxKind.OpenParenthesisToken or SyntaxKind.OpenBracketToken or
        SyntaxKind.AtParenthesisToken or SyntaxKind.AtBraceToken or SyntaxKind.OpenBraceToken or
        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.NotToken or
        SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken or
        SyntaxKind.AmpersandToken or SyntaxKind.DotToken;

    private static bool IsNamedBlockKeyword(SyntaxKind kind) => kind is
        SyntaxKind.BeginKeyword or SyntaxKind.ProcessKeyword or SyntaxKind.EndKeyword or
        SyntaxKind.CleanKeyword or SyntaxKind.DynamicParamKeyword;

    private static bool IsExpressionBoundary(SyntaxKind kind) =>
        IsSeparator(kind) || kind is SyntaxKind.EndOfFileToken or
            SyntaxKind.CloseParenthesisToken or SyntaxKind.CloseBraceToken;

    private static string DecodeStringLiteral(SyntaxToken token)
    {
        var text = token.Source.AsUtf8Span(token.Span);
        if (text.Length < 2)
        {
            return string.Empty;
        }

        // Escape processing belongs in the eventual expandable-string parser.
        return System.Text.Encoding.UTF8.GetString(text[1..^1]);
    }

    private static bool CanStartCommandArgument(SyntaxKind kind) => kind is
        SyntaxKind.IdentifierToken or SyntaxKind.ParameterToken or SyntaxKind.MinusMinusToken or
        SyntaxKind.VariableToken or SyntaxKind.StringToken or
        SyntaxKind.NumberToken or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or
        SyntaxKind.NullKeyword or SyntaxKind.OpenParenthesisToken or SyntaxKind.AtParenthesisToken or
        SyntaxKind.AtBraceToken or SyntaxKind.OpenBraceToken;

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
        SyntaxKind.DoKeyword => candidate is SyntaxKind.WhileKeyword or SyntaxKind.UntilKeyword,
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
