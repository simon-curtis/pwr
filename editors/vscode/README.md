# PWR Language Support

This extension runs the PWR .NET language server for typed `.pwr` files and
PowerShell `.ps1`, `.psm1`, and `.psd1` documents. The initial language-server
feature is live parser diagnostics with UTF-8 source spans mapped precisely to
LSP UTF-16 positions.

Hover shows the inferred type at each variable occurrence. Inlay hints show the
type inferred by each assignment, and reassignment updates the type only from
that point forward.

Navigation and editing support includes definitions, references, rename,
document and open-document workspace symbols, signature help, semantic tokens,
formatting and format code actions, folding ranges, and incoming/outgoing call
hierarchy for user-defined functions.

Built-in cmdlets, functions, and aliases provide hover information at command
positions, including pipeline stages. Hover shows their module, output type,
syntax or alias target, and available synopsis.

The bundled server is framework-dependent and requires the .NET 10 runtime.
Set `pwr.languageServer.path` to use another server DLL or a self-contained
server executable.

## F5 development

Open this `editors/vscode` directory as the VS Code workspace and press F5.
The **Run PWR LSP Extension** profile builds the TypeScript client and .NET
server, starts an Extension Development Host, and opens both the PWR and
PowerShell fixtures in `test-fixtures`.

Use **PWR Language Server** in the Output panel for server logs, or set
`pwr.trace.server` to `messages` or `verbose` in the development host to inspect
LSP traffic.
