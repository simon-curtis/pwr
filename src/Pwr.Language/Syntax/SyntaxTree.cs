using Pwr.Language.Diagnostics;
using Pwr.Language.Syntax.Parsing;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax;

public sealed class SyntaxTree : IDisposable
{
    private readonly GreenNodeArena _arena;

    private SyntaxTree(
        SourceText text,
        CompilationUnitSyntax root,
        IReadOnlyList<Diagnostic> diagnostics,
        int tokenCount,
        GreenNodeArena arena)
    {
        Text = text;
        Root = root;
        Diagnostics = diagnostics;
        TokenCount = tokenCount;
        _arena = arena;
    }

    public SourceText Text { get; }

    public CompilationUnitSyntax Root { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public int TokenCount { get; }

    public int StructuralNodeCount => _arena.Count;

    public static SyntaxTree Parse(
        string text,
        string? filePath = null,
        LanguageOptions? options = null) =>
        Parse(SourceText.From(text, filePath), options);

    public static SyntaxTree Parse(SourceText source, LanguageOptions? options = null)
    {
        using var parser = new Parser(source, options ?? LanguageOptions.PowerShell);
        var root = parser.ParseCompilationUnit();
        return new SyntaxTree(source, root, [.. parser.Diagnostics], parser.TokenCount, parser.Arena);
    }

    public static SyntaxTree ParseFile(string filePath, LanguageOptions? options = null) =>
        Parse(SourceText.FromUtf8(File.ReadAllBytes(filePath), filePath), options);

    public void Dispose() => _arena.Dispose();
}
