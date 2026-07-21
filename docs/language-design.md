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
5. `Runtime` lowers supported bound nodes to compact bytecode and executes them
   in frames against a persistent evaluation session. During the bytecode
   transition, constructs without an opcode lowering use the tree interpreter.

Bytecode separates source-oriented semantics from execution. Instructions use
runtime operator IDs rather than syntax kinds; function parameters and locals
are numeric frame slots, while script variables and functions live in the
session. Calls to same-program functions in return position lower to a tail-call
instruction. The VM evaluates the new arguments before clearing locals, binds
positional or named arguments directly from its value stack, switches to the
target function's instruction body and jumps to its entry without allocating
another call frame. A frame reserves the largest same-program local and operand
capacity, allowing direct and mutual tail recursion across different layouts.
Tail-position calls resolved through the session lower separately from direct
same-program tail calls. At execution the session form resolves the function by
name again, so a later definition and its latest parameter layout are
authoritative. Named call sites retain the spelling the caller supplied rather
than freezing the old canonical parameter name, allowing aliases and unique
prefixes to bind against a replacement definition. The VM can then switch
programs in the same loop, resizing its
local and operand buffers only when it first encounters a larger function.
Per-program global-slot arrays synchronize through one shared name-based store
at transitions and commit once at the outer evaluation boundary, preserving
current global values without per-transition allocations. Cancellation is
checked at every transition. Non-tail calls retain normal independent frames,
including across programs. A session is also an environment resolver, so later
REPL compilations can bind calls to functions declared by earlier submissions.

The session owns command dispatch. It resolves compiled functions,
host-registered intrinsic commands, and native executables on `PATH`. A command
receives ordinary arguments plus lazy pipeline input and returns an enumerable
success stream separately from error output. Intermediate bytecode operations
preserve that laziness; only the final evaluation boundary materializes values.
Registered commands may publish typed parameter metadata. The compiler binds
declared positional parameters, case-insensitive named parameters and unique
name or alias prefixes, mandatory presence, and switch presence; invalid
invocations are diagnostics and do not reach the handler. Exact canonical or
alias matches take precedence over longer prefix matches. The handler receives
the supplied values in source order
and as a case-insensitive bound-parameter map. Before dispatch, values for typed
host parameters pass through the runtime command converter. It supports
invariant scalar conversions, PowerShell Boolean truthiness, enums, arrays,
nullable/default values, and public single-string constructors. Conversion
failure becomes command error output and prevents handler invocation.
Parameters whose position is `-1` are named-only. Native commands deliberately
retain their unmodified raw argument vector.
`CommandParameterDefault` represents an omitted-value default without losing
the distinction between no default and an explicit null default. Registered
commands may also attach `ParameterValidationMetadata`; registration rejects
invalid arity, bounds, and regular expressions before a handler becomes
visible. Supplied values are converted and validated before mandatory checks,
then omitted static defaults are converted. Defaults do not participate in set
selection or validation.
Pipeline-enabled parameters bind one upstream record at a time in PowerShell's
exact-value, exact-property, converted-value, and converted-property phases.
Property lookup includes case-insensitive canonical names and aliases over
dictionaries, component-model descriptors, and public CLR properties. Exact
bindings may narrow the parameter set before conversion bindings are attempted.
Explicit arguments are never overwritten. A registered command with pipeline
metadata receives one handler call per record; a command without it continues
to receive the original lazy stream in one call. Iterators preserve downstream
early-stop disposal, check cancellation between records, and accumulate binding
and handler errors independently from success output.
Native stdout and stderr map to the two outputs, and native completion updates
`$LASTEXITCODE`. Purely synchronous managed stages remain a direct lazy pull
chain. The first asynchronous or native stage creates an execution plan with
named stages and bounded BCL channels; downstream asynchronous stages append to
that plan. Each port carries a sequence-tagged success envelope, while error,
warning, verbose, debug, information, and progress streams are recorded
separately. Capacity defaults to 32 and can be configured per session.

Native stdin, stdout, stderr, process exit, cancellation, and process-tree
termination are tasks owned by the same plan. Disposing an incompletely
consumed terminal stream cancels every upstream stage and waits for zero live
stages. Normal drain does not mark the plan canceled. Parameter conversion and
binding occur in the consumer stage, after backpressure, once per record.
`CancelActivePipelines()` and `WaitForPipelinesAsync()` provide explicit host
shutdown, and completion metrics expose identities, terminal states, peak
buffer occupancy, and live-stage count. Modules, providers, jobs, and remoting
can consume the public async-command/session contract without private runtime
hooks.

The portable VM uses an unboxed tagged value stack and indexed globals. A
compile-once numeric tier can translate compatible bytecode to CLR IL; this is
an execution optimization over the same lowered program, not a second language
or semantic pipeline. Numeric programs also have a compact register-form
interpreter that executes without runtime code generation. Explicit VM mode
selects that interpreter when eligible and the general tagged VM otherwise.
The CLR tier is selected only when it can preserve every observable result
type; unsupported results fall back to bytecode execution.

`Compilation.GetSemanticModel()` exposes the recoverable, source-oriented
result of semantic analysis. It records flow-sensitive types, symbols,
definitions, references, and binding diagnostics even when the syntax tree
contains errors. Hosts supply environment-specific automatic variables,
commands, and members through `ISemanticResolver`; inference remains in the
compiler rather than in the host.

The executable bound tree and semantic model have different consumers. The
semantic model retains source relationships for the language server, linter,
and refactoring tools. Lowering and execution consume the compact bound tree
only after blocking diagnostics have been checked.

`Compilation.GetBoundProgram()` exposes this tree to compiler consumers. Bound
expressions carry their flow-resolved type, references share their resolved
`SemanticSymbol`, and literals, variables, assignments, calls, member access,
collections, blocks, functions, branches, loops, loop control, and returns have
dedicated nodes. Missing or unsupported syntax becomes an explicit error node,
so later valid statements remain available to analysis and lowering.

Parser recovery inserts zero-width missing syntax instead of consuming the
start of a following statement. For example, `$result =` produces a missing
expression, while a following `$output = 40 + 2` remains an independent,
successfully bound assignment.

Function declarations, parameter lists, and bodies are first-class syntax.
Function names are declared before bodies are bound, allowing forward and
recursive calls to resolve. Each body receives a local semantic scope seeded by
its parameters. A missing `)` before the opening `{` is inserted without
discarding the body, and local statement recovery follows the same rules as the
top-level parser.

Both direct function parameter lists and PowerShell `param(...)` blocks use the
same parameter syntax and binder. Type constraints seed the parameter's static
type, including host-resolved .NET types, and malformed constraints insert a
missing `]` at the parameter variable rather than consuming later parameters or
body statements. Script parameter blocks seed the top-level scope; function
parameter blocks seed only their function scope.

User-function calls bind against those same parameter symbols. Named arguments
support case-insensitive exact names and unambiguous prefixes; positional
arguments bind in declaration order. Switch arguments do not consume a value.
Call-site parameter occurrences point back to their declarations, while
unknown, ambiguous, duplicate, missing-value, and excess positional arguments
produce local diagnostics without preventing later statements from binding.
At execution, typed arguments use the shared PowerShell value converter before
the body runs. Ordinary VM frames, interpreter frames, allocation-free tail
rebinding, and functions persisted across REPL submissions share the same
conversion and binding-error behaviour. `[Alias(...)]` names participate in
the same exact-then-prefix lookup as canonical names and resolve back to their
canonical parameter symbol. `[Parameter(Mandatory = $true)]` is checked both
during call binding and defensively when a runtime frame is populated; aliases
and mandatory flags persist in bytecode session metadata. The language server's `PWR1004` remains
a conservative static type-family diagnostic; it does not predict whether a
particular string value will convert successfully at runtime.

Advanced-function parameters may repeat `[Parameter()]` with distinct
`ParameterSetName` values. A parameter with no explicit set is common to every
declared set, while `Mandatory` on a set-specific declaration applies only when
that set is selected. Supplied set-specific parameters intersect the compatible
set list. A compatible `DefaultParameterSetName` takes precedence when more than
one set remains; without a default, mandatory satisfaction may identify one set,
otherwise binding reports ambiguity. Supplying parameters whose memberships do
not intersect reports no match. Set choice and set-specific mandatory checks run
before execution in semantic/bound calls and defensively in bytecode entry,
tail-call rebinding, interpreter fallback, and persisted-session calls.
As in `pwsh`, a default name need not also appear on a parameter declaration;
it still defines the selected fallback set for calls containing only common
parameters.
Registered commands express the same membership with `CommandParameterSet` and
an optional `defaultParameterSetName` passed to `RegisterCommand`. Their selected
set is available to the handler as `CommandContext.ParameterSetName`; ambiguous,
incompatible, or set-specific-mandatory failures do not invoke the handler.
`ValueFromPipeline` and `ValueFromPipelineByPropertyName` are retained on common
and set-specific `[Parameter()]` declarations. Downstream call sites defer
pipeline-satisfiable mandatory and ambiguity decisions until each record is
available. Each record then runs the four binding phases, conversion,
parameter-set resolution, and mandatory checks before the function body or host
handler executes. Failed records write error output and do not block later
records; empty input performs no per-record invocation. Bytecode functions,
tree-interpreted fallback functions, persisted session functions, and registered
commands use the same runtime binder.

Optional user-function defaults execute only after every caller- or
pipeline-supplied argument has converted and passed validation and after
mandatory presence is established. The runtime initializes omitted typed
parameters to their PowerShell null-conversion value, evaluates defaults in
declaration order so later defaults can read earlier parameters, and converts
each result to its declared type. Mandatory parameters never fall back to a
declared default, and default-produced values are not validation inputs. A
compact bytecode prologue records supplied state only for parameters that have
defaults; tail-call frame rebinding refreshes those flags without allocating a
new frame. Interpreter fallback and persisted-session calls use the same order.

The initial declarative validation set is `ValidateNotNull`,
`ValidateNotNullOrEmpty`, `ValidateRange`, `ValidateSet`, `ValidatePattern`,
`ValidateLength`, and `ValidateCount`. Attribute operands must be constants;
length/count bounds must be ordered non-negative integers and patterns must be
valid regular expressions. Conversion precedes validation, `ValidateSet` and
patterns compare case-insensitively, collection element validation is applied
where appropriate, and regex matching has a finite timeout. A failure produces
one binding error and prevents body or handler execution; per-record pipeline
binding skips only the rejected record.

Function output inference includes explicit `return` expressions and ordinary
expression statements because PowerShell writes both to the success stream.
No output produces `void`, one common output type is retained, and conflicting
or dynamic output becomes `any`. Function bodies are bound before top-level
executable statements, so a forward top-level call receives the inferred type.
Outputs inside newly parsed control-flow constructs remain conservative until
their CFG and fixed-point data-flow lowering is implemented.

`if`, `elseif`, and `else` clauses are first-class recoverable syntax. Each
branch starts from the same incoming flow state; exhaustive branches retain a
common resulting type, while missing or conflicting paths merge to `any`.
Missing condition delimiters are inserted before the body without consuming
the body or following statement.

Every compiler-owned function body lazily exposes a compact `ControlFlowGraph` with
entry, exit, condition, and ordinary blocks connected by unconditional, true,
and false edges. Explicit returns terminate their path at the exit block. The
graph retains syntax operations for diagnostics and later data-flow passes.

`while` and `foreach` loops are also first-class recoverable syntax. A `foreach`
collection's element type seeds the loop variable inside the body. Because both
loops may execute zero times, body writes merge with the incoming state and
become `any` when the paths disagree. The loop variable remains visible after
`foreach`, matching PowerShell's scope behavior, but is conservatively `any`
when the collection may be empty. Bare `break` and `continue` are diagnosed
outside a loop without preventing later statements from binding. Labelled loops
and labelled `break`/`continue` are first-class recoverable syntax; validating
label targets belongs to the data-flow/linter pass.

The compiler-owned linter validates those targets and reports unused variables
and parameters, unreachable statements, invalid or duplicate labels, and empty
catch blocks. It is execution-free, returns stable `PWR2xxx` rule identifiers
through `Compilation.GetLintDiagnostics()`, and is shared by the CLI and
language server. These warnings do not participate in binding or evaluation.

Loop control flow uses the same lazy graph. A loop condition has true and false
successors, ordinary body exits and `continue` form back edges to the condition,
and `break` targets the post-loop block. Nested loops use the innermost loop's
targets. Traditional `for`, `do while`, `do until`, and `switch` forms are
first-class recoverable syntax and bound nodes, as are
`try`/`catch`/`finally`, `throw`, and `exit`. Assignment and
compound-assignment expressions plus prefix/postfix increment and decrement
support `for` clauses without token-group fallbacks. Pipelines, script-block
arguments, casts, type expressions, indexing, instance/static member access,
and invocation are explicit syntax and bound expression nodes. Function-body
`param(...)` declarations bind to the same parameter symbols as parenthesized
function parameters, and script parameter blocks remain explicit in the bound
tree. Missing delimiters retain these nodes and their children, giving
syntax-driven linter rules a stable surface.

Bytecode lowering treats `switch` as a cancellable input loop. Strings and null
are single inputs; other enumerables are processed item by item. Exact,
wildcard, and regular-expression modes accept PowerShell's unique modifier
prefixes and optional case sensitivity, with bounded regex evaluation. Every
matching clause runs in source order, while `default` runs once for each input
that matched no clause. A hidden matched flag and scoped local for
`$_`/`$PSItem` preserve nested-switch behavior without overwriting an outer
value. `continue` advances to the next input, `break` disposes the enumerator
and exits the switch, and labels can target either the switch or an enclosing
loop. Predicate scriptblock clauses use bytecode regions with scoped automatic
variables and captured output; the interpreter fallback shares
the same collection, output, automatic-variable, and control-flow rules.

Exception lowering records source-independent try, typed-catch, and finally
ranges on each bytecode function. A single VM transfer mechanism handles
normal region exit, `return`, labelled and unlabelled `break`/`continue`,
explicit `throw`, rethrow, runtime failure, and cancellation. Before a transfer
reaches its destination, every exited `finally` range runs from inner to outer;
a nested region inside a running `finally` preserves the suspended outer
transfer. Explicit throws and eligible VM, conversion, parameter-binding, member,
and host-command failures select the first compatible catch by their underlying
exception type. An untyped catch is the fallback. Each catch receives the same
structured `RuntimeErrorRecord` through its scoped `$_`/`$PSItem`; a bare
`throw` preserves that record and exception identity. `$Error` stores records
newest-first across persistent-session submissions and is bounded to 256 entries.
Cancellation bypasses catches but still runs cleanup. Uncaught explicit throws
terminate evaluation, while uncaught runtime and binding failures write an error
and continue at the next statement. Non-terminating command errors do not enter
catch unless `-ErrorAction Stop` or `$ErrorActionPreference = 'Stop'` escalates
them. Tail-call lowering is
disabled inside protected and handler bodies, and the session flushes globals
after the unwind even when cancellation propagates. The tree-interpreter path
uses the same typed-catch, rethrow, error-output, and finally rules when another
unsupported construct requires fallback.

Script attributes such as `[CmdletBinding()]` and parameter attributes such as
`[Parameter()]` and validation annotations are distinct from type constraints.
Attribute names and argument expressions remain directly queryable, while a
parameter retains its ordered attribute list, optional type constraint, and
optional default-value expression in both syntax and bound metadata.

`using` directives, `filter` and `workflow` declarations, function named
blocks, typed `trap` statements, and enums are also first-class. Enum members
retain explicit constant expressions, and named blocks expose ordinary block
statements to semantic analysis and linting rather than hiding their bodies in
token groups.

## Module and scope runtime

The runtime session owns a global `RuntimeScope` and `AsyncLocal` active and
module-publication scope chains. Variable lookup walks parents; explicit
`global:`, `script:`, `local:`, and `private:` qualifiers select their declared
target. Bytecode canonicalizes non-local global slots so qualified writes and
ordinary reads share state, while interpreter fallback uses the same session
scope accessors. Persisted bytecode functions retain their owning module scope,
so invocation can enter isolated state without copying private values into the
caller. Script and function publication scopes separately model local module
imports without adding allocations to ordinary function calls.

`ModuleRuntime` separates discovery, initialization, and publication. Ordered
module roots use host filesystem casing rules; semantic-version directories are
selected highest-first subject to minimum, maximum, or exact constraints.
Canonical identities deduplicate imports, per-identity gates provide
exactly-once concurrent initialization, and an async-local dependency chain
rejects cycles without confusing independent imports. Failed initialization is
not published and can be retried.

Manifest parsing is deliberately not script evaluation. Its constrained reader
accepts literals, arrays, and nested data tables needed by module metadata and
rejects executable subexpressions. Every manifest-relative component is checked
component-by-component after link resolution to keep it within the module root.
Script modules and nested scripts share one module scope; arbitrary `.dll`
modules are rejected until a public PWR adapter contract exists.

Publication records exported functions, aliases, and variables plus its caller
scope. Unqualified lookup walks imports newest-first and honors visibility,
prefixes, and no-clobber; `ModuleName\\CommandName` remains deterministic.
Autoload consults a shared, thread-safe export catalog only after registered and
native command lookup fails, observes `$PSModuleAutoLoadingPreference`, and
caches negative results. Import, removal, force reload, and module-path changes
invalidate the relevant session cache. Running frames retain direct function
and scope references, so removal invalidates future lookup without corrupting
in-flight execution.

Core CLR types, arrays, and PowerShell-style generic names resolve in the
compiler without requiring a host-specific semantic resolver. Script-block
parameter blocks may be followed by a same-line statement, and the format
operator retains comma-separated arguments as one expression. These forms are
therefore available consistently to the CLI, linter, and language server.

Assignments to PowerShell preference variables are observable runtime
configuration and are excluded from the unused-variable lint rule.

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
