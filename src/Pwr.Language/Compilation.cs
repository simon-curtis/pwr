using Pwr.Language.Binding;
using Pwr.Language.Diagnostics;
using Pwr.Language.Linting;
using Pwr.Language.Runtime;
using Pwr.Language.Semantics;
using Pwr.Language.Semantics.Analysis;
using Pwr.Language.Syntax;
using Pwr.Language.Text;

namespace Pwr.Language;

public sealed class Compilation : IDisposable
{
    private Compilation(SyntaxTree syntaxTree, LanguageOptions options)
    {
        SyntaxTree = syntaxTree;
        Options = options;
    }

    public SyntaxTree SyntaxTree { get; }

    public LanguageOptions Options { get; }

    public static Compilation CreateScript(
        string text,
        LanguageOptions? options = null,
        string? filePath = null)
    {
        var effectiveOptions = options ?? LanguageOptions.PowerShell;
        return new Compilation(SyntaxTree.Parse(text, filePath, effectiveOptions), effectiveOptions);
    }

    public static Compilation CreateScript(SourceText source, LanguageOptions? options = null)
    {
        var effectiveOptions = options ?? LanguageOptions.PowerShell;
        return new Compilation(SyntaxTree.Parse(source, effectiveOptions), effectiveOptions);
    }

    /// <summary>
    /// Returns false when the parser reached the end of the supplied text while
    /// waiting for a closing token. Interactive hosts use this to collect a
    /// complete multi-line submission before compiling it.
    /// </summary>
    public static bool IsCompleteSubmission(SourceText source, LanguageOptions? options = null)
    {
        using var syntaxTree = SyntaxTree.Parse(source, options ?? LanguageOptions.PowerShell);
        return !syntaxTree.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Expected ", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("found EndOfFileToken", StringComparison.Ordinal));
    }

    public EvaluationResult Evaluate(EvaluationSession? session = null)
    {
        session ??= new EvaluationSession();
        using var publicationScope = SyntaxTree.Text.FilePath is null
            ? null
            : session.EnterScriptPublicationScope(SyntaxTree.Text.FilePath);
        var errorStart = session.ErrorCount;
        var streamStart = session.GetStreamIndices();
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(SyntaxTree.Diagnostics);
        diagnostics.AddRange(SemanticAnalyzer.Analyze(SyntaxTree, Options));

        var semanticModel = GetSemanticModel(session);
        diagnostics.AddRange(semanticModel.Diagnostics);
        var binder = new Binder(semanticModel, session);
        var program = binder.Bind(SyntaxTree.Root.Statements);
        diagnostics.AddRange(program.Diagnostics);
        if (diagnostics.Count != 0)
        {
            return new EvaluationResult(null, [.. diagnostics]);
        }

        if (BytecodeCompiler.TryCompile(program, out var bytecode, out _))
        {
            var virtualMachine = new VirtualMachine(bytecode!, session);
            var value = virtualMachine.Execute();
            var streams = session.GetStreamsSince(streamStart);
            return new EvaluationResult(
                value,
                [],
                ExecutionEngine.Bytecode,
                session.GetErrorsSince(errorStart),
                virtualMachine.SuccessOutput,
                session.GetErrorRecordsSince(errorStart),
                streams.Warnings,
                streams.Verbose,
                streams.Debug,
                streams.Information,
                streams.Progress);
        }

        var interpreter = new Interpreter(program, session);
        var interpretedValue = interpreter.Evaluate();
        var interpretedStreams = session.GetStreamsSince(streamStart);
        return new EvaluationResult(
            interpretedValue, [], ExecutionEngine.TreeInterpreter, session.GetErrorsSince(errorStart),
            StructuredErrors: session.GetErrorRecordsSince(errorStart),
            Warnings: interpretedStreams.Warnings,
            VerboseMessages: interpretedStreams.Verbose,
            DebugMessages: interpretedStreams.Debug,
            InformationMessages: interpretedStreams.Information,
            ProgressMessages: interpretedStreams.Progress);
    }

    /// <summary>
    /// Compiles this script once for repeated bytecode execution. Unsupported
    /// constructs are reported separately from source diagnostics so callers
    /// can choose whether to use the transitional tree interpreter.
    /// </summary>
    public BytecodeCompilationResult CompileBytecode(EvaluationSession? session = null)
    {
        session ??= new EvaluationSession();
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(SyntaxTree.Diagnostics);
        diagnostics.AddRange(SemanticAnalyzer.Analyze(SyntaxTree, Options));
        var semanticModel = GetSemanticModel(session);
        diagnostics.AddRange(semanticModel.Diagnostics);
        var program = new Binder(semanticModel, session).Bind(SyntaxTree.Root.Statements);
        diagnostics.AddRange(program.Diagnostics);
        if (diagnostics.Count != 0)
        {
            return new BytecodeCompilationResult(null, [.. diagnostics], null);
        }
        if (!BytecodeCompiler.TryCompile(program, out var bytecode, out var reason))
        {
            return new BytecodeCompilationResult(null, [], reason);
        }
        return new BytecodeCompilationResult(new CompiledScript(bytecode!), [], null);
    }

    /// <summary>
    /// Creates a recoverable semantic model for this compilation. Environment-
    /// specific command, member, and automatic-variable symbols can be supplied
    /// by the host without moving semantic inference out of the compiler.
    /// </summary>
    public SemanticModel GetSemanticModel(ISemanticResolver? resolver = null)
    {
        var builder = new SemanticModelBuilder(resolver);
        return builder.Build(SyntaxTree);
    }

    /// <summary>
    /// Binds the script to a typed, syntax-independent tree. Error nodes retain
    /// the surrounding structure when parsing or symbol resolution fails.
    /// </summary>
    public BoundProgram GetBoundProgram(ISemanticResolver? resolver = null)
    {
        var semanticModel = GetSemanticModel(resolver);
        return new Binder(semanticModel).Bind(SyntaxTree.Root.Statements);
    }

    /// <summary>
    /// Returns syntax, language-mode, and semantic diagnostics without executing
    /// the script. Binding diagnostics are available on <see cref="GetBoundProgram"/>.
    /// </summary>
    public IReadOnlyList<Diagnostic> GetDiagnostics(ISemanticResolver? resolver = null)
        => GetDiagnostics(GetSemanticModel(resolver));

    /// <summary>
    /// Returns diagnostics using an already-created model, avoiding duplicate
    /// binding for latency-sensitive hosts.
    /// </summary>
    public IReadOnlyList<Diagnostic> GetDiagnostics(SemanticModel semanticModel)
    {
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(SyntaxTree.Diagnostics);
        diagnostics.AddRange(SemanticAnalyzer.Analyze(SyntaxTree, Options));
        diagnostics.AddRange(semanticModel.Diagnostics);
        return [.. diagnostics];
    }

    /// <summary>Returns non-blocking quality diagnostics without executing the script.</summary>
    public IReadOnlyList<LintDiagnostic> GetLintDiagnostics(ISemanticResolver? resolver = null)
    {
        var semanticModel = GetSemanticModel(resolver);
        return Linter.Analyze(this, semanticModel);
    }

    public void Dispose() => SyntaxTree.Dispose();
}
