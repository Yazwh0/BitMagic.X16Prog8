// Finds the tools (Java, the Prog8 compiler and 64tass), compiles with them, keeps the variables dump the
// debugger needs, and puts the compiler's messages in the Problems view.
import * as vscode from 'vscode';
import * as cp from 'child_process';
import * as crypto from 'crypto';
import * as fs from 'fs';
import * as https from 'https';
import * as os from 'os';
import * as path from 'path';
import { CompilerMessage, compilerArguments, compilerCommand, compilerMessages, parseCompilerOutput, varsFile } from './launch';

/** The Prog8 release the extension downloads when there isn't one (and that the debugger is tested with). */
export const prog8Version = '12.3.5';
const jarName = `prog8c-${prog8Version}-all.jar`;

export interface Tools {
    prog8c: string;
    java?: string;
    tass64: string;
}

export interface CompileResult {
    prg: string;
    tools: Tools;
}

export class Compiler implements vscode.Disposable {
    private readonly diagnostics = vscode.languages.createDiagnosticCollection('prog8');

    constructor(private readonly context: vscode.ExtensionContext, private readonly output: vscode.OutputChannel) {
    }

    private get settings() {
        return vscode.workspace.getConfiguration('bitMagicX16Prog8');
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

    /** Java, prog8c and 64tass, offering to download prog8c and saying where to get the others. */
    async findTools(): Promise<Tools | undefined> {
        const prog8c = await this.findProg8c();
        if (!prog8c)
            return undefined;

        let java: string | undefined;
        if (/\.jar$/i.test(prog8c)) {
            java = await this.findJava();
            if (!java)
                return undefined;
        }

        const tass64 = await this.findTass64();
        if (!tass64)
            return undefined;

        return { prog8c, java, tass64 };
    }

    private async findProg8c(): Promise<string | undefined> {
        const setting = this.settings.get<string>('compilerPath', '').trim();
        if (setting) {
            const file = fs.existsSync(setting) && fs.statSync(setting).isDirectory()
                ? fs.readdirSync(setting).filter(f => /^prog8c.*\.jar$/i.test(f)).sort().reverse().map(f => path.join(setting, f))[0]
                : setting;
            if (file && fs.existsSync(file))
                return file;
            vscode.window.showErrorMessage(`The Prog8 compiler isn't at '${setting}' (bitMagicX16Prog8.compilerPath).`);
            return undefined;
        }

        const fromEnvironment = process.env.PROG8C;
        if (fromEnvironment && fs.existsSync(fromEnvironment))
            return fromEnvironment;

        // the same cache the debugger's own tests use, then the extension's
        const caches = [
            path.join(process.env.LOCALAPPDATA ?? path.join(os.homedir(), '.local', 'share'), 'BitMagic', 'Prog8', prog8Version, jarName),
            this.downloadedJar(),
        ];
        const cached = caches.find(f => fs.existsSync(f));
        if (cached)
            return cached;

        const onPath = await which(process.platform === 'win32' ? 'prog8c.cmd' : 'prog8c') ?? await which('prog8c');
        if (onPath)
            return onPath;

        const choice = await vscode.window.showInformationMessage(
            `The Prog8 compiler isn't installed. Download Prog8 ${prog8Version} from its GitHub releases? (It needs Java 17 or later.)`, 'Download', 'Set Path');
        if (choice === 'Set Path') {
            vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.compilerPath');
            return undefined;
        }
        if (choice !== 'Download')
            return undefined;

        try {
            await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `Downloading Prog8 ${prog8Version}` }, async () => {
                const jar = this.downloadedJar();
                fs.mkdirSync(path.dirname(jar), { recursive: true });
                await fetch(`https://github.com/irmen/prog8/releases/download/v${prog8Version}/${jarName}`, jar + '.download');
                fs.renameSync(jar + '.download', jar);
                this.output.appendLine(`Downloaded Prog8 ${prog8Version} to ${jar}`);
            });
            return this.downloadedJar();
        } catch (e: any) {
            vscode.window.showErrorMessage(`Couldn't download Prog8: ${e.message ?? e}`);
            return undefined;
        }
    }

    private downloadedJar(): string {
        return path.join(this.context.globalStorageUri.fsPath, 'prog8', prog8Version, jarName);
    }

    private async findJava(): Promise<string | undefined> {
        const exe = process.platform === 'win32' ? 'java.exe' : 'java';
        const setting = this.settings.get<string>('javaPath', '').trim();
        const candidates: (string | undefined)[] = [];
        if (setting)
            candidates.push(fs.existsSync(setting) && fs.statSync(setting).isDirectory() ? path.join(setting, 'bin', exe) : setting);
        if (process.env.JAVA_HOME)
            candidates.push(path.join(process.env.JAVA_HOME, 'bin', exe));
        candidates.push(await which(exe));
        if (process.platform === 'win32')
            candidates.push(...windowsJdks(exe));

        const found = candidates.find(c => c && fs.existsSync(c));
        if (found)
            return found;

        const choice = await vscode.window.showErrorMessage(
            setting ? `Java isn't at '${setting}' (bitMagicX16Prog8.javaPath).` : 'Prog8 needs Java 17 or later, which isn\'t installed (or isn\'t on the PATH).',
            'Get Java', 'Set Path');
        if (choice === 'Get Java')
            vscode.env.openExternal(vscode.Uri.parse('https://adoptium.net/'));
        else if (choice === 'Set Path')
            vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.javaPath');
        return undefined;
    }

    private async findTass64(): Promise<string | undefined> {
        const exe = process.platform === 'win32' ? '64tass.exe' : '64tass';
        const setting = this.settings.get<string>('tass64Path', '').trim();
        const candidates: (string | undefined)[] = [];
        if (setting)
            candidates.push(fs.existsSync(setting) && fs.statSync(setting).isDirectory() ? path.join(setting, exe) : setting);
        if (process.env.TASS64)
            candidates.push(process.env.TASS64);
        candidates.push(await which(exe));
        if (process.env.LOCALAPPDATA)
            candidates.push(path.join(process.env.LOCALAPPDATA, 'Programs', '64tass', exe));

        const found = candidates.find(c => c && fs.existsSync(c));
        if (found)
            return found;

        const choice = await vscode.window.showErrorMessage(
            setting ? `64tass isn't at '${setting}' (bitMagicX16Prog8.tass64Path).` : 'Prog8 needs the 64tass assembler (1.58 or later), which isn\'t installed (or isn\'t on the PATH).',
            'Get 64tass', 'Set Path');
        if (choice === 'Get 64tass')
            vscode.env.openExternal(vscode.Uri.parse('https://sourceforge.net/projects/tass64/files/binaries/'));
        else if (choice === 'Set Path')
            vscode.commands.executeCommand('workbench.action.openSettings', 'bitMagicX16Prog8.tass64Path');
        return undefined;
    }

    dispose() {
        this.diagnostics.dispose();
    }
}

/** JDKs in the usual Windows folders, newest first. */
function windowsJdks(exe: string): string[] {
    const programFiles = process.env.ProgramFiles ?? 'C:\\Program Files';
    const found: string[] = [];
    for (const vendor of ['Eclipse Adoptium', 'Java', 'Microsoft', 'Zulu']) {
        const folder = path.join(programFiles, vendor);
        if (!fs.existsSync(folder))
            continue;
        for (const jdk of fs.readdirSync(folder).sort().reverse())
            found.push(path.join(folder, jdk, 'bin', exe));
    }
    return found;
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

function which(name: string): Promise<string | undefined> {
    return new Promise(resolve => {
        cp.execFile(process.platform === 'win32' ? 'where' : 'which', [name], { windowsHide: true }, (error, stdout) => {
            const first = error ? undefined : stdout.split(/\r?\n/).find(l => l.trim());
            resolve(first?.trim());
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
