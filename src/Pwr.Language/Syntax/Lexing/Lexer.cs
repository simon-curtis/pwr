using System.Buffers.Text;
using System.Text;
using Pwr.Language.Diagnostics;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Lexing;

internal ref struct Lexer
{
    private readonly SourceText _source;
    private readonly LanguageOptions _options;
    private readonly DiagnosticBag _diagnostics;
    private Utf8Reader _reader;

    public Lexer(SourceText source, LanguageOptions options)
    {
        _source = source;
        _options = options;
        _diagnostics = new DiagnosticBag();
        _reader = new Utf8Reader(source.AsUtf8Span());
    }

    public DiagnosticBag Diagnostics => _diagnostics;

    private byte Current => _reader.Current;

    private byte Peek(int offset) => _reader.Peek(offset);

    public LexedToken Lex()
    {
        SkipTrivia();
        var start = _reader.Position;
        if (_reader.IsAtEnd)
        {
            return Token(SyntaxKind.EndOfFileToken, start, 0);
        }

        if (Current is (byte)'\r' or (byte)'\n')
        {
            _reader.Advance(Current == (byte)'\r' && Peek(1) == (byte)'\n' ? 2 : 1);
            return Token(SyntaxKind.NewLineToken, start, _reader.Position - start);
        }

        if (IsAsciiDigit(Current))
        {
            return LexNumber();
        }

        if (Current is (byte)'\'' or (byte)'"')
        {
            return LexString();
        }

        if (Current == (byte)'$')
        {
            return LexVariable();
        }

        if (Current == (byte)'-' && IsLetterAtOffset(1))
        {
            return LexDashWord();
        }

        if (IsBareWordStart())
        {
            return LexBareWord();
        }

        if (Current == (byte)'@' && Peek(1) == (byte)'{')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.AtBraceToken, start, 2);
        }

        if (Current == (byte)'@' && Peek(1) == (byte)'(')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.AtParenthesisToken, start, 2);
        }

        if (Current == (byte)':' && Peek(1) == (byte)':')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.ColonColonToken, start, 2);
        }

        if (Current == (byte)'+' && Peek(1) == (byte)'+')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.PlusPlusToken, start, 2);
        }

        if (Current == (byte)'+' && Peek(1) == (byte)'=')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.PlusEqualsToken, start, 2);
        }

        if (Current == (byte)'-' && Peek(1) == (byte)'-')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.MinusMinusToken, start, 2);
        }

        if (Current == (byte)'-' && Peek(1) == (byte)'=')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.MinusEqualsToken, start, 2);
        }

        if (Current == (byte)'*' && Peek(1) == (byte)'=')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.StarEqualsToken, start, 2);
        }

        if (Current == (byte)'/' && Peek(1) == (byte)'=')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.SlashEqualsToken, start, 2);
        }

        if (Current == (byte)'.' && Peek(1) == (byte)'.')
        {
            _reader.Advance(2);
            return Token(SyntaxKind.RangeToken, start, 2);
        }

        var current = Current;
        _reader.Advance();
        var kind = current switch
        {
            (byte)'+' => SyntaxKind.PlusToken,
            (byte)'-' => SyntaxKind.MinusToken,
            (byte)'*' => SyntaxKind.StarToken,
            (byte)'/' => SyntaxKind.SlashToken,
            (byte)'=' => SyntaxKind.EqualsToken,
            (byte)':' => SyntaxKind.ColonToken,
            (byte)';' => SyntaxKind.SemicolonToken,
            (byte)'(' => SyntaxKind.OpenParenthesisToken,
            (byte)')' => SyntaxKind.CloseParenthesisToken,
            (byte)'{' => SyntaxKind.OpenBraceToken,
            (byte)'}' => SyntaxKind.CloseBraceToken,
            (byte)'[' => SyntaxKind.OpenBracketToken,
            (byte)']' => SyntaxKind.CloseBracketToken,
            (byte)'.' => SyntaxKind.DotToken,
            (byte)',' => SyntaxKind.CommaToken,
            (byte)'|' => SyntaxKind.PipeToken,
            (byte)'&' => SyntaxKind.AmpersandToken,
            _ => SyntaxKind.BadToken,
        };

        if (kind == SyntaxKind.BadToken)
        {
            var span = new TextSpan(start, 1);
            _diagnostics.Report(span, $"Unexpected byte 0x{current:X2} ('{_source.GetText(span)}').");
        }

        return Token(kind, start, 1);
    }

    private LexedToken LexNumber()
    {
        var start = _reader.Position;
        while (IsAsciiDigit(Current))
        {
            _reader.Advance();
        }

        var span = TextSpan.FromBounds(start, _reader.Position);
        if (!Utf8Parser.TryParse(_source.AsUtf8Span(span), out long value, out var consumed) || consumed != span.Length)
        {
            _diagnostics.Report(span, "Integer literal is outside the supported 64-bit range.");
        }

        return new LexedToken(SyntaxKind.NumberToken, span, value);
    }

    private LexedToken LexString()
    {
        var start = _reader.Position;
        var quote = Current;
        _reader.Advance();
        while (!_reader.IsAtEnd)
        {
            if (Current == (byte)'`' && quote == (byte)'"' && Peek(1) != 0)
            {
                _reader.Advance(2);
                continue;
            }

            if (Current == quote)
            {
                if (Peek(1) == quote)
                {
                    _reader.Advance(2);
                    continue;
                }

                break;
            }

            _reader.Advance();
        }

        if (Current == quote)
        {
            _reader.Advance();
        }
        else
        {
            _diagnostics.Report(TextSpan.FromBounds(start, _reader.Position), "Unterminated string literal.");
        }

        return Token(SyntaxKind.StringToken, start, _reader.Position - start);
    }

    private LexedToken LexVariable()
    {
        var start = _reader.Position;
        _reader.Advance();
        if (Current == (byte)'{')
        {
            _reader.Advance();
            while (!_reader.IsAtEnd && Current != (byte)'}')
            {
                _reader.Advance();
            }

            if (Current == (byte)'}')
            {
                _reader.Advance();
            }
        }
        else
        {
            while (TryAdvanceVariableNamePart())
            {
            }

            if (Current == (byte)':' && IsVariableNamePartAtOffset(1))
            {
                _reader.Advance();
                while (TryAdvanceVariableNamePart())
                {
                }
            }
        }

        var span = TextSpan.FromBounds(start, _reader.Position);
        if (span.Length == 1)
        {
            _diagnostics.Report(span, "Expected a variable name after '$'.");
        }

        var text = _source.AsUtf8Span(span);
        var kind = EqualsAsciiIgnoreCase(text, "$true"u8)
            ? SyntaxKind.TrueKeyword
            : EqualsAsciiIgnoreCase(text, "$false"u8)
                ? SyntaxKind.FalseKeyword
                : EqualsAsciiIgnoreCase(text, "$null"u8)
                    ? SyntaxKind.NullKeyword
                    : SyntaxKind.VariableToken;
        return new LexedToken(kind, span);
    }

    private LexedToken LexDashWord()
    {
        var start = _reader.Position;
        _reader.Advance();
        while (TryAdvanceDashWordPart())
        {
        }

        var span = TextSpan.FromBounds(start, _reader.Position);
        return new LexedToken(LookupDashOperator(_source.AsUtf8Span(span)), span);
    }

    private LexedToken LexBareWord()
    {
        var start = _reader.Position;
        _ = TryAdvanceBareWordStart();
        while (TryAdvanceBareWordPart())
        {
        }

        var span = TextSpan.FromBounds(start, _reader.Position);
        return new LexedToken(LookupKeyword(_source.AsUtf8Span(span)), span);
    }

    private void SkipTrivia()
    {
        while (true)
        {
            while (IsHorizontalWhitespace(Current) ||
                   (Current == (byte)'`' && Peek(1) is (byte)'\r' or (byte)'\n'))
            {
                if (Current == (byte)'`')
                {
                    _reader.Advance();
                    _reader.Advance(Current == (byte)'\r' && Peek(1) == (byte)'\n' ? 2 : 1);
                }
                else
                {
                    _reader.Advance();
                }
            }

            if (Current == (byte)'#' && Peek(1) != (byte)'>')
            {
                while (!_reader.IsAtEnd && Current is not ((byte)'\r' or (byte)'\n'))
                {
                    _reader.Advance();
                }

                continue;
            }

            if (Current == (byte)'<' && Peek(1) == (byte)'#')
            {
                var start = _reader.Position;
                _reader.Advance(2);
                while (!_reader.IsAtEnd && !(Current == (byte)'#' && Peek(1) == (byte)'>'))
                {
                    _reader.Advance();
                }

                if (_reader.IsAtEnd)
                {
                    _diagnostics.Report(TextSpan.FromBounds(start, _reader.Position), "Unterminated block comment.");
                    return;
                }

                _reader.Advance(2);
                continue;
            }

            return;
        }
    }

    private SyntaxKind LookupKeyword(ReadOnlySpan<byte> text)
    {
        if (_options.Mode == LanguageMode.TypedPwr && EqualsAsciiIgnoreCase(text, "let"u8)) return SyntaxKind.LetKeyword;
        if (EqualsAsciiIgnoreCase(text, "function"u8)) return SyntaxKind.FunctionKeyword;
        if (EqualsAsciiIgnoreCase(text, "param"u8)) return SyntaxKind.ParamKeyword;
        if (EqualsAsciiIgnoreCase(text, "if"u8)) return SyntaxKind.IfKeyword;
        if (EqualsAsciiIgnoreCase(text, "elseif"u8)) return SyntaxKind.ElseIfKeyword;
        if (EqualsAsciiIgnoreCase(text, "else"u8)) return SyntaxKind.ElseKeyword;
        if (EqualsAsciiIgnoreCase(text, "foreach"u8)) return SyntaxKind.ForEachKeyword;
        if (EqualsAsciiIgnoreCase(text, "for"u8)) return SyntaxKind.ForKeyword;
        if (EqualsAsciiIgnoreCase(text, "in"u8)) return SyntaxKind.InKeyword;
        if (EqualsAsciiIgnoreCase(text, "while"u8)) return SyntaxKind.WhileKeyword;
        if (EqualsAsciiIgnoreCase(text, "until"u8)) return SyntaxKind.UntilKeyword;
        if (EqualsAsciiIgnoreCase(text, "do"u8)) return SyntaxKind.DoKeyword;
        if (EqualsAsciiIgnoreCase(text, "switch"u8)) return SyntaxKind.SwitchKeyword;
        if (EqualsAsciiIgnoreCase(text, "try"u8)) return SyntaxKind.TryKeyword;
        if (EqualsAsciiIgnoreCase(text, "catch"u8)) return SyntaxKind.CatchKeyword;
        if (EqualsAsciiIgnoreCase(text, "finally"u8)) return SyntaxKind.FinallyKeyword;
        if (EqualsAsciiIgnoreCase(text, "throw"u8)) return SyntaxKind.ThrowKeyword;
        if (EqualsAsciiIgnoreCase(text, "return"u8)) return SyntaxKind.ReturnKeyword;
        if (EqualsAsciiIgnoreCase(text, "continue"u8)) return SyntaxKind.ContinueKeyword;
        if (EqualsAsciiIgnoreCase(text, "break"u8)) return SyntaxKind.BreakKeyword;
        if (EqualsAsciiIgnoreCase(text, "exit"u8)) return SyntaxKind.ExitKeyword;
        if (EqualsAsciiIgnoreCase(text, "default"u8)) return SyntaxKind.DefaultKeyword;
        if (EqualsAsciiIgnoreCase(text, "using"u8)) return SyntaxKind.UsingKeyword;
        if (EqualsAsciiIgnoreCase(text, "namespace"u8)) return SyntaxKind.NamespaceKeyword;
        if (EqualsAsciiIgnoreCase(text, "module"u8)) return SyntaxKind.ModuleKeyword;
        if (EqualsAsciiIgnoreCase(text, "assembly"u8)) return SyntaxKind.AssemblyKeyword;
        if (EqualsAsciiIgnoreCase(text, "begin"u8)) return SyntaxKind.BeginKeyword;
        if (EqualsAsciiIgnoreCase(text, "process"u8)) return SyntaxKind.ProcessKeyword;
        if (EqualsAsciiIgnoreCase(text, "end"u8)) return SyntaxKind.EndKeyword;
        if (EqualsAsciiIgnoreCase(text, "clean"u8)) return SyntaxKind.CleanKeyword;
        if (EqualsAsciiIgnoreCase(text, "dynamicparam"u8)) return SyntaxKind.DynamicParamKeyword;
        if (EqualsAsciiIgnoreCase(text, "trap"u8)) return SyntaxKind.TrapKeyword;
        if (EqualsAsciiIgnoreCase(text, "filter"u8)) return SyntaxKind.FilterKeyword;
        if (EqualsAsciiIgnoreCase(text, "workflow"u8)) return SyntaxKind.WorkflowKeyword;
        if (EqualsAsciiIgnoreCase(text, "enum"u8)) return SyntaxKind.EnumKeyword;
        return SyntaxKind.IdentifierToken;
    }

    private static SyntaxKind LookupDashOperator(ReadOnlySpan<byte> text)
    {
        if (EqualsAsciiIgnoreCase(text, "-not"u8)) return SyntaxKind.NotToken;
        if (EqualsAsciiIgnoreCase(text, "-eq"u8)) return SyntaxKind.EqualsEqualsToken;
        if (EqualsAsciiIgnoreCase(text, "-ne"u8)) return SyntaxKind.NotEqualsToken;
        if (EqualsAsciiIgnoreCase(text, "-lt"u8)) return SyntaxKind.LessToken;
        if (EqualsAsciiIgnoreCase(text, "-le"u8)) return SyntaxKind.LessOrEqualsToken;
        if (EqualsAsciiIgnoreCase(text, "-gt"u8)) return SyntaxKind.GreaterToken;
        if (EqualsAsciiIgnoreCase(text, "-ge"u8)) return SyntaxKind.GreaterOrEqualsToken;
        if (EqualsAsciiIgnoreCase(text, "-and"u8)) return SyntaxKind.AndToken;
        if (EqualsAsciiIgnoreCase(text, "-or"u8)) return SyntaxKind.OrToken;
        if (EqualsAsciiIgnoreCase(text, "-match"u8)) return SyntaxKind.MatchToken;
        if (EqualsAsciiIgnoreCase(text, "-in"u8)) return SyntaxKind.InToken;
        if (EqualsAsciiIgnoreCase(text, "-as"u8)) return SyntaxKind.AsToken;
        if (EqualsAsciiIgnoreCase(text, "-join"u8)) return SyntaxKind.JoinToken;
        if (EqualsAsciiIgnoreCase(text, "-f"u8)) return SyntaxKind.FormatToken;
        return SyntaxKind.ParameterToken;
    }

    private static LexedToken Token(SyntaxKind kind, int start, int length) =>
        new(kind, new TextSpan(start, length));

    private bool IsBareWordStart()
    {
        if (Current < 0x80)
        {
            return Current == (byte)'_' || IsAsciiLetter(Current) || Current == (byte)'\\';
        }

        return _reader.TryReadRune(out var rune, out _) && Rune.IsLetter(rune);
    }

    private bool TryAdvanceBareWordStart()
    {
        if (!IsBareWordStart())
        {
            return false;
        }

        return AdvanceCurrentRune();
    }

    private bool TryAdvanceBareWordPart()
    {
        if (Current < 0x80)
        {
            if (Current == (byte)'_' || IsAsciiLetterOrDigit(Current) ||
                Current is (byte)'-' or (byte)'\\' or (byte)':' or (byte)'?')
            {
                _reader.Advance();
                return true;
            }

            return false;
        }

        if (_reader.TryReadRune(out var rune, out var width) && Rune.IsLetterOrDigit(rune))
        {
            _reader.Advance(width);
            return true;
        }

        return false;
    }

    private bool TryAdvanceDashWordPart()
    {
        if (Current < 0x80)
        {
            if (IsAsciiLetterOrDigit(Current) || Current is (byte)'-' or (byte)'_')
            {
                _reader.Advance();
                return true;
            }

            return false;
        }

        if (_reader.TryReadRune(out var rune, out var width) && Rune.IsLetterOrDigit(rune))
        {
            _reader.Advance(width);
            return true;
        }

        return false;
    }

    private bool TryAdvanceVariableNamePart()
    {
        if (Current < 0x80)
        {
            if (Current is (byte)'_' or (byte)'?' || IsAsciiLetterOrDigit(Current))
            {
                _reader.Advance();
                return true;
            }

            return false;
        }

        if (_reader.TryReadRune(out var rune, out var width) && Rune.IsLetterOrDigit(rune))
        {
            _reader.Advance(width);
            return true;
        }

        return false;
    }

    private bool IsVariableNamePartAtOffset(int offset)
    {
        var value = Peek(offset);
        if (value < 0x80)
        {
            return value is (byte)'_' or (byte)'?' || IsAsciiLetterOrDigit(value);
        }

        return Rune.DecodeFromUtf8(_reader.Remaining[offset..], out var rune, out _) == System.Buffers.OperationStatus.Done &&
               Rune.IsLetterOrDigit(rune);
    }

    private bool IsLetterAtOffset(int offset)
    {
        var value = Peek(offset);
        if (value < 0x80)
        {
            return IsAsciiLetter(value);
        }

        return Rune.DecodeFromUtf8(_reader.Remaining[offset..], out var rune, out _) == System.Buffers.OperationStatus.Done &&
               Rune.IsLetter(rune);
    }

    private bool AdvanceCurrentRune()
    {
        if (Current < 0x80)
        {
            _reader.Advance();
            return true;
        }

        if (_reader.TryReadRune(out _, out var width))
        {
            _reader.Advance(width);
            return true;
        }

        return false;
    }

    private static bool EqualsAsciiIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var index = 0; index < left.Length; index++)
        {
            var a = left[index];
            var b = right[index];
            if (a == b)
            {
                continue;
            }

            if (ToLowerAscii(a) != ToLowerAscii(b))
            {
                return false;
            }
        }

        return true;
    }

    private static byte ToLowerAscii(byte value) =>
        value is >= (byte)'A' and <= (byte)'Z' ? (byte)(value | 0x20) : value;

    private static bool IsAsciiLetter(byte value) =>
        value is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z';

    private static bool IsAsciiDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';

    private static bool IsAsciiLetterOrDigit(byte value) => IsAsciiLetter(value) || IsAsciiDigit(value);

    private static bool IsHorizontalWhitespace(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\f' or (byte)'\v';
}
