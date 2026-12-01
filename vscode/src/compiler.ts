// Compiles with the tools tools.ts finds, keeps the variables dump the debugger needs, and puts the compiler's
// messages in the Problems view. Also says when a tool is missing: when a Prog8 workspace opens, on the
// Check Tools command, and when building.
import * as vscode from 'vscode';
import * as cp from 'child_process';
import * as crypto from 'crypto';
import * as fs from 'fs';
import * as https from 'https';
import * as path from 'path';
import { CompilerMessage, compilerArguments, compilerCommand, compilerMessages, parseCompilerOutput, varsFile } from './launch';
import { ToolCheck, ToolProblem, ToolSettings, checkTools, jarName, prog8Version } from './tools';

export interface Tools {
    prog8c: string;
    java?: string;
    tass64: string;
}

export interface CompileResult {
    prg: string;
    tools: Tools;
}

const quietKey = 'x16prog8.toolCheckQuiet';

export class Compiler implements vscode.Disposable {
    private readonly diagnostics = vscode.languages.createDiagnosticCollection('prog8');

    constructor(private readonly context: vscode.ExtensionContext, private readonly output: vscode.OutputChannel) {
    }

    private toolSettings(): ToolSettings {
        const settings = vscode.workspace.getConfiguration('bitMagicX16Prog8');
        return {
            compilerPath: settings.get<string>('compilerPath', ''),
            javaPath: settings.get<string>('javaPath', ''),
            tass64Path: settings.get<string>('tass64Path', ''),
            downloadedJar: this.downloadedJar(),
        };
    }

    /**
     * Compiles a Prog8 program into outputFolder, keeping the variables dump next to the .prg. Returns
     * undefined, having shown why, if it failed or a tool is missing.
     */
    async compile(source: string, outputFolder: string, extra: string[], optimise: boolean): Promise<CompileResult | undefined> {
        const tools = await this.findTools();
        if (!tools)
            return undefined;

        fs.mkdirSync(outputFolder, { recursive: true });
        const cwd = path.dirname(source);
        const command = compilerCommand(tools.prog8c, tools.java, compilerArguments(path.basename(source), outputFolder, extra, optimise));
        this.output.appendLine(`> ${command.exe} ${command.args.join(' ')}`);

        const result = await vscode.window.withProgress(
            { location: vscode.ProgressLocation.Window, title: `Prog8: compiling ${path.basename(source)}` },
            () => run(command.exe, command.args, cwd, tools.tass64));

        const messages = compilerMessages(result.stdout, result.stderr);
        if (messages.length > 0)
            this.output.appendLine(messages);
        this.show(parseCompilerOutput(messages));

        if (result.error) {
            vscode.window.showErrorMessage(`Prog8 couldn't be run: ${result.error}`);
            return undefined;
        }

        const stem = path.basename(source, path.extname(source));
        const prg = path.join(outputFolder, stem + '.prg');
        if (result.code !== 0 || !fs.existsSync(prg)) {
            const choice = await vscode.window.showErrorMessage(`Prog8 couldn't compile ${path.basename(source)}.`, 'Show Problems', 'Show Output');
            if (choice === 'Show Problems')
                vscode.commands.executeCommand('workbench.actions.view.problems');
            else if (choice === 'Show Output')
                this.output.show();
            return undefined;
        }

        const vars = varsFile(result.stdout, cwd);
        if (!vars) {
            vscode.window.showErrorMessage('Prog8 didn\'t print its variables dump, which the debugger needs. Is it an older Prog8?');
            return undefined;
        }
        fs.writeFileSync(path.join(outputFolder, stem + '.p8vars'), vars);
        return { prg, tools };
    }

    private show(messages: CompilerMessage[]) {
        this.diagnostics.clear();
        const byFile = new Map<string, vscode.Diagnostic[]>();
        for (const m of messages.filter(m => m.severity !== 'info')) {
            const position = new vscode.Position(Math.max(0, m.line - 1), Math.max(0, m.column - 1));
            const d = new vscode.Diagnostic(new vscode.Range(position, position), m.message,
                m.severity === 'error' ? vscode.DiagnosticSeverity.Error : vscode.DiagnosticSeverity.Warning);
            d.source = 'prog8';
            const file = path.normalize(m.file);
            byFile.set(file, [...(byFile.get(file) ?? []), d]);
        }
        for (const [file, list] of byFile)
            this.diagnostics.set(vscode.Uri.file(file), list);
    }

    /**
     * The library's sources, for showing and stepping through them: written once per compiler by
     * prog8c -libdump into the extension's storage.
     */
    async libraryFolder(tools: Tools): Promise<string | undefined> {
        let stamp = tools.prog8c;
        try {
            stamp += fs.statSync(tools.prog8c).mtimeMs;
        } catch {
            // a launcher on the PATH
        }
        const folder = path.join(this.context.globalStorageUri.fsPath, 'library', crypto.createHash('sha1').update(stamp).digest('hex').slice(0, 12));
        if (fs.existsSync(folder) && fs.readdirSync(folder).some(f => f.startsWith('prog8lib')))
            return folder;

        fs.mkdirSync(folder, { recursive: true });
        const command = compilerCommand(tools.prog8c, tools.java, ['-libdump', folder]);
        const result = await run(command.exe, command.args, folder, tools.tass64);
        if (result.code !== 0) {
            this.output.appendLine(`Couldn't write the Prog8 library's sources: ${result.error ?? result.stderr}`);
            return undefined;
        }
        return folder;
    }

    // ---- the tools

    /** The tools for a build, or undefined having said what's missing (and offered to download Prog8). */
    async findTools(): Promise<Tools | undefined> {
        let check = await checkTools(this.toolSettings());
        this.log(check);

        // the one thing that can be fetched: offer it, then look again
        if (check.problems.some(p => p.tool === 'prog8c' && !p.warning) && !this.toolSettings().compilerPath.trim()) {
            if (!await this.offerDownload())
                return undefined;
            check = await checkTools(this.toolSettings());
        }

        const blocking = check.problems.filter(p => !p.warning);
        if (blocking.length > 0) {
            this.showProblem(blocking[0], vscode.window.showErrorMessage, []);
            return undefined;
        }
        if (!check.prog8c || !check.tass64)
            return undefined;
        return { prog8c: check.prog8c, java: check.java, tass64: check.tass64 };
    }

    /** When a Prog8 workspace opens: warn about anything missing, unless told not to. */
    async checkOnStartup(): Promise<void> {
        if (this.context.globalState.get<boolean>(quietKey))
            return;
        const check = await checkTools(this.toolSettings());
        this.log(check);
        for (const problem of check.problems)
            this.showProblem(problem, vscode.window.showWarningMessage, ['Don\'t Show Again']);
    }

    /** The Check Tools command: what was found, and what's wrong. */
    async checkCommand(): Promise<void> {
        await this.context.globalState.update(quietKey, false);
        const check = await checkTools(this.toolSettings());
        this.log(check);
        this.output.show(true);
        if (check.problems.length === 0) {
            vscode.window.showInformationMessage(`X16 Prog8: everything's there. Prog8 ${path.basename(check.prog8c ?? '')}${check.javaVersion ? `, Java ${check.javaVersion}` : ''}, 64tass.`);
            return;
        }
        for (const problem of check.problems)
            this.showProblem(problem, problem.warning ? vscode.window.showWarningMessage : vscode.window.showErrorMessage, []);
    }

    private log(check: ToolCheck) {
        this.output.appendLine(`Tools: Prog8 ${check.prog8c ?? 'not found'}; Java ${check.java ? `${check.javaVersion} ${check.java}` : check.prog8c && !/\.jar$/i.test(check.prog8c) ? '(the launcher\'s own)' : 'not found'}; 64tass ${check.tass64 ?? 'not found'}`);
        for (const p of check.problems)
            this.output.appendLine(`  ${p.warning ? 'warning' : 'missing'}: ${p.message}`);
    }

    /** A problem as a message, with buttons to fix it. */
    private async showProblem(problem: ToolProblem, show: (message: string, ...items: string[]) => Thenable<string | undefined>, more: string[]) {
        const fixes: Record<string, [string, () => void][]> = {
            prog8c: [
                ['Set Path', () => vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.compilerPath')],
                ['Download', async () => { await this.offerDownload(false); }],
            ],
            java: [
                ['Get Java', () => vscode.env.openExternal(vscode.Uri.parse('https://adoptium.net/'))],
                ['Set Path', () => vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.javaPath')],
            ],
            tass64: [
                ['Get 64tass', () => vscode.env.openExternal(vscode.Uri.parse('https://sourceforge.net/projects/tass64/files/binaries/'))],
                ['Set Path', () => vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.tass64Path')],
            ],
        };
        const actions = problem.warning ? [] : fixes[problem.tool];
        const choice = await show(`X16 Prog8: ${problem.message}`, ...actions.map(a => a[0]), ...more);
        if (choice === 'Don\'t Show Again')
            await this.context.globalState.update(quietKey, true);
        else
            actions.find(a => a[0] === choice)?.[1]();
    }

    /** Offers to download the pinned Prog8 (asking first unless the user already chose to). True if there's one now. */
    private async offerDownload(ask = true): Promise<boolean> {
        if (ask) {
            const choice = await vscode.window.showInformationMessage(
                `The Prog8 compiler isn't installed (or isn't on the PATH). Download Prog8 ${prog8Version} from its GitHub releases? It needs Java 17 or later.`,
                'Set Path', 'Download');
            if (choice === 'Set Path')
                vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.compilerPath');
            if (choice !== 'Download')
                return false;
        }

        try {
            await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `Downloading Prog8 ${prog8Version}` }, async () => {
                const jar = this.downloadedJar();
                fs.mkdirSync(path.dirname(jar), { recursive: true });
                await fetch(`https://github.com/irmen/prog8/releases/download/v${prog8Version}/${jarName}`, jar + '.download');
                fs.renameSync(jar + '.download', jar);
                this.output.appendLine(`Downloaded Prog8 ${prog8Version} to ${jar}`);
            });
            return true;
        } catch (e: any) {
            vscode.window.showErrorMessage(`Couldn't download Prog8: ${e.message ?? e}`);
            return false;
        }
    }

    private downloadedJar(): string {
        return path.join(this.context.globalStorageUri.fsPath, 'prog8', prog8Version, jarName);
    }

    dispose() {
        this.diagnostics.dispose();
    }
}

interface RunResult { code: number | null; stdout: string; stderr: string; error?: string; }

/** Runs a tool, with 64tass's folder first on the PATH (prog8c runs it from there). */
function run(exe: string, args: string[], cwd: string, tass64?: string): Promise<RunResult> {
    const env = { ...process.env };
    if (tass64) {
        const key = Object.keys(env).find(k => k.toUpperCase() === 'PATH') ?? 'PATH';
        env[key] = path.dirname(tass64) + path.delimiter + (env[key] ?? '');
    }
    return new Promise(resolve => {
        cp.execFile(exe, args, { cwd, env, windowsHide: true, maxBuffer: 64 * 1024 * 1024, shell: /\.(cmd|bat)$/i.test(exe) }, (error, stdout, stderr) => {
            const code = error ? (typeof (error as any).code === 'number' ? (error as any).code : null) : 0;
            resolve({ code, stdout: stdout ?? '', stderr: stderr ?? '', error: code === null && error ? error.message : undefined });
        });
    });
}

/** Downloads a URL to a file, following redirects (GitHub's release downloads redirect). */
function fetch(url: string, file: string, redirects = 5): Promise<void> {
    return new Promise((resolve, reject) => {
        https.get(url, { headers: { 'User-Agent': 'bitmagic-x16prog8' } }, response => {
            const status = response.statusCode ?? 0;
            if (status >= 300 && status < 400 && response.headers.location && redirects > 0) {
                response.resume();
                fetch(new URL(response.headers.location, url).toString(), file, redirects - 1).then(resolve, reject);
                return;
            }
            if (status !== 200) {
                response.resume();
                reject(new Error(`HTTP ${status}`));
                return;
            }
            const stream = fs.createWriteStream(file);
            response.pipe(stream);
            stream.on('finish', () => stream.close(() => resolve()));
            stream.on('error', reject);
        }).on('error', reject);
    });
}
