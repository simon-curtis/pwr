# PWR language design

PWR has two language modes with one runtime.

## PowerShell mode

`.ps1` files and the default command-line mode are the compatibility surface.
PWR-specific keywords are not enabled in this mode. The long-term rule is that
a script accepted here should have PowerShell-compatible observable behaviour.

## Typed PWR mode

`.pwr` files, or `--typed`, enable a gradual, statically checked superset. The
first extension is an explicitly typed declaration:

```powershell
let $answer: int = 40 + 2
```

The annotation is checked before execution. It does not introduce a second
runtime value model: values remain ordinary .NET objects, and `any` is the
escape hatch for dynamic PowerShell and .NET interop.

PowerShell already supports runtime-enforced constraints such as
`[int]$answer`. Typed PWR is intended to add the parts those constraints do not:

- inference and compile-time errors;
- nullability and control-flow narrowing;
- typed collections and generic .NET APIs;
- records, discriminated unions, and exhaustive matching;
- editor-quality symbols and diagnostics from the same semantic model used at
  runtime.

The TypeScript lesson is more important than its syntax: preserve the original
language and runtime semantics, make adoption incremental, and permit dynamic
code at every boundary.

## Execution pipeline

Source passes through five explicit layers:

1. `Syntax/Lexing` scans source into compact tokens. Token text is sliced from
   the source lazily.
2. `Syntax/Parsing` builds a structural concrete syntax tree and recovers from
   errors. Trivia preservation will be added with the compact green tree.
3. `Semantics/Analysis` owns language-mode, flow, and compatibility rules.
4. `Binding` resolves names and types into a compact executable bound tree.
5. `Runtime` interprets the bound tree against an evaluation session.

These are folders and namespaces inside one assembly for now. They should
become separate assemblies only if profiling or independent consumers justify
the boundary.

## Allocation model

Parsing is zero-copy with respect to file contents. `SourceText` owns the UTF-8
byte array once, `Utf8Reader` is a stack-only cursor over `ReadOnlySpan<byte>`,
and every `TextSpan` contains byte offsets. ASCII PowerShell syntax stays on a
single-byte fast path; Unicode identifiers and diagnostic columns decode
`Rune` values only when necessary. String contents are decoded only when a
semantic consumer requests their value.

Lexed tokens are readonly value types held in a parser-owned pooled buffer. A
64-token `[InlineArray]` keeps short-script staging on the stack; larger scripts
spill directly into `ArrayPool<T>`. Delimiter structure is stored as compact
green-node values addressed by integer handles. Its arena keeps the first 32
nodes in an `[InlineArray]` and spills into `ArrayPool<T>` only for larger trees.
Public red `TokenGroupSyntax` objects are projected lazily during traversal,
rather than allocated while parsing. `SyntaxTree` and `Compilation` are
disposable so their pooled arena storage is returned deterministically.

## Compatibility rules

- Typed features are opt-in and cannot silently change `.ps1` parsing.
- Existing dynamic constructs continue to work and are typed as `any` when the
  checker cannot prove more.
- Static types must describe the same .NET objects that flow through pipelines;
  there is no boxed PWR-only object universe.
- Compatibility and performance claims require executable tests and benchmarks.
