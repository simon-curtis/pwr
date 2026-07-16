import * as fs from 'node:fs';
import * as path from 'node:path';
import * as vscode from 'vscode';
import {
    LanguageClient,
    LanguageClientOptions,
    ServerOptions,
} from 'vscode-languageclient/node';

let client: LanguageClient | undefined;

export async function activate(context: vscode.ExtensionContext): Promise<void> {
    const output = vscode.window.createOutputChannel('PWR Language Server', { log: true });
    context.subscriptions.push(output);

    try {
        const configuredPath = vscode.workspace
            .getConfiguration('pwr')
            .get<string>('languageServer.path', '')
            .trim();
        const serverPath = configuredPath.length > 0
            ? configuredPath
            : context.asAbsolutePath(path.join('server', 'Pwr.LanguageServer.dll'));

        if (!fs.existsSync(serverPath)) {
            output.appendLine(`Language server not found: ${serverPath}`);
            void vscode.window.showErrorMessage(
                'PWR language server was not found. Rebuild the extension or set pwr.languageServer.path.');
            return;
        }

        const serverOptions = createServerOptions(serverPath);
        const clientOptions: LanguageClientOptions = {
            documentSelector: [
                { scheme: 'file', language: 'pwr' },
                { scheme: 'untitled', language: 'pwr' },
                { scheme: 'file', language: 'powershell' },
                { scheme: 'untitled', language: 'powershell' },
                { scheme: 'file', pattern: '**/*.ps1' },
                { scheme: 'file', pattern: '**/*.psm1' },
                { scheme: 'file', pattern: '**/*.psd1' },
            ],
            outputChannel: output,
            traceOutputChannel: output,
            synchronize: {
                configurationSection: 'pwr',
            },
        };

        client = new LanguageClient(
            'pwrLanguageServer',
            'PWR Language Server',
            serverOptions,
            clientOptions);
        context.subscriptions.push(client);
        await client.start();
    } catch (error: unknown) {
        client = undefined;
        const message = error instanceof Error ? error.message : String(error);
        output.appendLine(`PWR language server activation was contained: ${message}`);
        void vscode.window.showErrorMessage(`PWR language server could not start: ${message}`);
    }
}

export async function deactivate(): Promise<void> {
    const activeClient = client;
    client = undefined;
    if (activeClient === undefined) {
        return;
    }

    try {
        await activeClient.stop();
    } catch {
        // VS Code may already have terminated the process during shutdown.
    }
}

function createServerOptions(serverPath: string): ServerOptions {
    const isManagedAssembly = path.extname(serverPath).toLowerCase() === '.dll';
    const command = isManagedAssembly ? 'dotnet' : serverPath;
    const args = isManagedAssembly ? [serverPath] : [];
    return {
        run: { command, args },
        debug: { command, args },
    };
}
