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
import { buildKey, copyBuild, isCurrent, writeStamp } from './buildCache';
import { Release, ToolCheck, ToolProblem, ToolSettings, checkTools, jarName, parseReleases, prog8Version, resolveVersion, supportedReleases, supportedText } from './tools';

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
const releasesKey = 'x16prog8.releases';
/** How long the list of Prog8 releases is kept before asking GitHub again (for latest and latest-beta). */
const releasesFor = 12 * 60 * 60 * 1000;

export class Compiler implements vscode.Disposable {
    private readonly diagnostics = vscode.languages.createDiagnosticCollection('prog8');

    constructor(private readonly context: vscode.ExtensionContext, private readonly output: vscode.OutputChannel) {
    }

    private async toolSettings(): Promise<ToolSettings> {
        const settings = vscode.workspace.getConfiguration('bitMagicX16Prog8');
        const version = await this.chosenVersion();
        return {
            compilerPath: settings.get<string>('compilerPath', ''),
            javaPath: settings.get<string>('javaPath', ''),
            tass64Path: settings.get<string>('tass64Path', ''),
            downloadedJar: this.downloadedJar(),
            version,
            versionFolder: version ? this.versionFolder(version) : undefined,
        };
    }

    // ---- Prog8 versions

    /** The version bitMagicX16Prog8.prog8Version asks for, with latest and latest-beta worked out; undefined for the tested one. */
    private async chosenVersion(): Promise<string | undefined> {
        const settings = vscode.workspace.getConfiguration('bitMagicX16Prog8');
        let setting = settings.get<string>('prog8Version', '').trim();
        // the dropdown can't be typed in, so Other means the text setting below it
        if (setting.toLowerCase() === 'other') {
            setting = settings.get<string>('prog8VersionOther', '').trim();
            if (!setting)
                this.output.appendLine(`Prog8 Version is Other, but Prog8 Version Other is empty, so using ${prog8Version}.`);
        }
        if (!setting)
            return undefined;
        if (!/^latest(-beta)?$/i.test(setting))
            return resolveVersion(setting, []);

        const releases = await this.releases(false);
        const version = releases ? resolveVersion(setting, releases) : undefined;
        if (!version)
            this.output.appendLine(`Couldn't work out which Prog8 '${setting}' is (no list of releases from GitHub), so using ${prog8Version}.`);
        return version;
    }

    /** Prog8's releases with a compiler jar, newest first: from GitHub, or the copy kept from the last time. */
    async releases(fresh: boolean): Promise<Release[] | undefined> {
        const kept = this.context.globalState.get<{ at: number; releases: Release[] }>(releasesKey);
        if (!fresh && kept && Date.now() - kept.at < releasesFor)
            return kept.releases;
        try {
            const releases = parseReleases(JSON.parse(await fetchText('https://api.github.com/repos/irmen/prog8/releases?per_page=100')));
            await this.context.globalState.update(releasesKey, { at: Date.now(), releases });
            return releases;
        } catch (e: any) {
            this.output.appendLine(`Couldn't get Prog8's releases from GitHub: ${e.message ?? e}`);
            return kept?.releases;
        }
    }

    private versionFolder(version: string): string {
        return path.join(this.context.globalStorageUri.fsPath, 'prog8', version);
    }

    private readonly downloads = new Map<string, Promise<boolean>>();

    /** Downloads a Prog8 version's compiler into the extension's storage, once even if asked for twice at the same time. */
    private downloadVersion(version: string): Promise<boolean> {
        let download = this.downloads.get(version);
        if (!download) {
            download = this.fetchVersion(version).finally(() => this.downloads.delete(version));
            this.downloads.set(version, download);
        }
        return download;
    }

    /** Whether a version's compiler is already downloaded. */
    private hasVersion(version: string): boolean {
        const folder = this.versionFolder(version);
        return fs.existsSync(folder) && fs.readdirSync(folder).some(f => f.toLowerCase().endsWith('.jar'));
    }

    /** The setting changed (in the Settings page, settings.json or Choose Prog8 Version): fetch the version now, not at the first build. */
    async settingsChanged(): Promise<void> {
        this.library = undefined;
        const version = await this.chosenVersion();
        if (version && !this.hasVersion(version) && await this.downloadVersion(version))
            vscode.window.setStatusBarMessage(`X16 Prog8: Prog8 ${version} is ready`, 5000);
    }

    private async fetchVersion(version: string): Promise<boolean> {
        const release = (await this.releases(false))?.find(r => r.version === version) ?? (await this.releases(true))?.find(r => r.version === version);
        if (!release) {
            vscode.window.showErrorMessage(`X16 Prog8: there's no Prog8 release '${version}' with a compiler on GitHub (bitMagicX16Prog8.prog8Version).`);
            return false;
        }
        try {
            await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `Downloading Prog8 ${version}` }, async () => {
                const jar = path.join(this.versionFolder(version), release.jarName);
                fs.mkdirSync(path.dirname(jar), { recursive: true });
                await fetch(release.jarUrl, jar + '.download');
                fs.renameSync(jar + '.download', jar);
                this.output.appendLine(`Downloaded Prog8 ${version} to ${jar}`);
            });
            return true;
        } catch (e: any) {
            vscode.window.showErrorMessage(`Couldn't download Prog8 ${version}: ${e.message ?? e}`);
            return false;
        }
    }

    /** The Choose Prog8 Version command: pick from the releases on GitHub the debugger supports, betas included. */
    async chooseVersion(): Promise<void> {
        const all = await vscode.window.withProgress({ location: vscode.ProgressLocation.Window, title: 'Getting Prog8\'s releases' }, () => this.releases(true));
        const releases = all ? supportedReleases(all) : undefined;
        if (!releases || releases.length === 0) {
            vscode.window.showErrorMessage('X16 Prog8: couldn\'t get the list of Prog8 releases from GitHub.');
            return;
        }

        const currentSetting = vscode.workspace.getConfiguration('bitMagicX16Prog8').get<string>('prog8Version', '').trim();
        const current = currentSetting.toLowerCase() === 'other'
            ? vscode.workspace.getConfiguration('bitMagicX16Prog8').get<string>('prog8VersionOther', '').trim()
            : currentSetting;
        const latest = releases.find(r => !r.prerelease)?.version;
        type Item = vscode.QuickPickItem & { value: string };
        const mark = (value: string) => (value === current ? '$(check) ' : '');
        const items: Item[] = [
            { label: `${mark('')}Tested (${prog8Version})`, description: 'the version the debugger is made and tested with', value: '' },
            { label: `${mark('latest')}Latest release`, description: latest ? `now ${latest}` : '', value: 'latest' },
            { label: `${mark('latest-beta')}Latest, including betas`, description: `now ${releases[0].version}`, value: 'latest-beta' },
            { label: `Releases the debugger supports (${supportedText})`, kind: vscode.QuickPickItemKind.Separator, value: '' },
            ...releases.map(r => ({
                label: `${mark(r.version)}${r.version}`,
                description: [r.prerelease ? 'beta' : '', r.version === latest ? 'latest' : '', r.version === prog8Version ? 'tested' : '', r.published.slice(0, 10)].filter(s => s).join(' · '),
                value: r.version,
            })),
        ];

        const picked = await vscode.window.showQuickPick(items, { title: 'Prog8 version', placeHolder: 'The Prog8 compiler to build with' });
        if (!picked)
            return;
        // the change itself starts the download (settingsChanged); wait for it here. A release newer than the
        // dropdown's list goes in as Other, with the version in the text setting
        const config = vscode.workspace.getConfiguration('bitMagicX16Prog8');
        const listed: string[] = this.context.extension.packageJSON?.contributes?.configuration?.properties?.['bitMagicX16Prog8.prog8Version']?.enum ?? [];
        if (listed.length === 0 || listed.includes(picked.value)) {
            await config.update('prog8Version', picked.value, vscode.ConfigurationTarget.Global);
        } else {
            await config.update('prog8VersionOther', picked.value, vscode.ConfigurationTarget.Global);
            await config.update('prog8Version', 'other', vscode.ConfigurationTarget.Global);
        }
        const version = picked.value ? await this.chosenVersion() : undefined;
        if (version && !this.hasVersion(version))
            await this.downloadVersion(version);
        if (vscode.workspace.getConfiguration('bitMagicX16Prog8').get<string>('compilerPath', '').trim())
            vscode.window.showWarningMessage('X16 Prog8: bitMagicX16Prog8.compilerPath is set, and it wins over the chosen version. Clear it to use this one.');
        else
            vscode.window.setStatusBarMessage(`X16 Prog8: building with Prog8 ${version ?? prog8Version}`, 5000);
    }

    /**
     * Compiles a Prog8 program into outputFolder, keeping the variables dump next to the .prg. Returns
     * undefined, having shown why, if it failed or a tool is missing.
     */
    async compile(source: string, outputFolder: string, extra: string[], optimise: boolean): Promise<CompileResult | undefined> {
        const tools = await this.findTools();
        if (!tools)
            return undefined;

        const started = Date.now();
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
        this.stamp(source, outputFolder, tools, extra, optimise, started);
        return { prg, tools };
    }

    /**
     * For F5: the build in outputFolder if it's still current, or a current background build copied there, or
     * else a compile. Returns undefined, having shown why, if compiling failed or a tool is missing.
     */
    async compileIfChanged(source: string, outputFolder: string, extra: string[], optimise: boolean, backgroundFolder: string): Promise<CompileResult | undefined> {
        const tools = await this.quietTools();
        if (tools) {
            const key = Compiler.key(source, tools, extra, optimise);
            const prg = path.join(outputFolder, path.basename(source, path.extname(source)) + '.prg');
            if (isCurrent(source, outputFolder, key)) {
                this.output.appendLine(`${path.basename(source)} hasn't changed since it was built: not compiling it again.`);
                return { prg, tools };
            }
            if (isCurrent(source, backgroundFolder, key)) {
                try {
                    copyBuild(source, backgroundFolder, outputFolder);
                    this.output.appendLine(`${path.basename(source)} was compiled when it was saved: using that build.`);
                    return { prg, tools };
                } catch (e: any) {
                    this.output.appendLine(`Couldn't copy the build made when it was saved, so compiling: ${e.message ?? e}`);
                }
            }
        }
        return this.compile(source, outputFolder, extra, optimise);
    }

    /**
     * Compiles a program for its symbols and messages, without a word if it can't: when a file's saved, into the
     * extension's storage rather than the build folder a debug session reads. It's compiled the way F5 would, so F5
     * can use it (compileIfChanged). Never downloads or asks for tools. Returns whether it compiled.
     */
    async compileInBackground(source: string, outputFolder: string, extra: string[], optimise: boolean): Promise<boolean> {
        const tools = await this.quietTools();
        if (!tools)
            return false;

        const started = Date.now();
        fs.mkdirSync(outputFolder, { recursive: true });
        const cwd = path.dirname(source);
        const command = compilerCommand(tools.prog8c, tools.java, compilerArguments(path.basename(source), outputFolder, extra, optimise));
        const result = await vscode.window.withProgress(
            { location: vscode.ProgressLocation.Window, title: `Prog8: checking ${path.basename(source)}` },
            () => run(command.exe, command.args, cwd, tools.tass64));
        if (result.error)
            return false;

        this.show(parseCompilerOutput(compilerMessages(result.stdout, result.stderr)));
        const stem = path.basename(source, path.extname(source));
        const vars = varsFile(result.stdout, cwd);
        if (result.code !== 0 || !vars || !fs.existsSync(path.join(outputFolder, stem + '.prg')))
            return false;
        fs.writeFileSync(path.join(outputFolder, stem + '.p8vars'), vars);
        this.stamp(source, outputFolder, tools, extra, optimise, started);
        return true;
    }

    private library: Promise<string | undefined> | undefined;

    /**
     * The library's sources, for hovers and Go to Definition, without a word if the tools aren't there: dumped the
     * first time (a second or so), then kept until the Prog8 version changes.
     */
    libraryFolderQuietly(): Promise<string | undefined> {
        this.library ??= this.quietTools().then(tools => tools ? this.libraryFolder(tools) : undefined).then(folder => {
            if (!folder)
                this.library = undefined; // try again next time: the tools may have arrived
            return folder;
        }, () => {
            this.library = undefined;
            return undefined;
        });
        return this.library;
    }

    /** The tools, if they're all there and good; undefined (without a word) if not. */
    private async quietTools(): Promise<Tools | undefined> {
        const check = await checkTools(await this.toolSettings());
        if (!check.prog8c || !check.tass64 || check.problems.some(p => !p.warning && !p.info))
            return undefined;
        return { prog8c: check.prog8c, java: check.java, tass64: check.tass64 };
    }

    /** How a program's compiled: the compiler and its arguments, wherever the output goes. */
    private static key(source: string, tools: Tools, extra: string[], optimise: boolean): string {
        return buildKey(tools.prog8c, compilerArguments(path.basename(source), '', extra, optimise));
    }

    /** Records a build that's succeeded, so F5 can tell whether it's still current. */
    private stamp(source: string, outputFolder: string, tools: Tools, extra: string[], optimise: boolean, started: number) {
        try {
            writeStamp(source, outputFolder, Compiler.key(source, tools, extra, optimise), started);
        } catch (e: any) {
            this.output.appendLine(`Couldn't record the build, so the next one compiles again: ${e.message ?? e}`);
        }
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
        const settings = await this.toolSettings();
        let check = await checkTools(settings);
        this.log(check);

        // the one thing that can be fetched: a chosen version is downloaded (it was asked for); otherwise offer to
        if (check.problems.some(p => p.downloadable) && settings.version) {
            if (!await this.downloadVersion(settings.version))
                return undefined;
            check = await checkTools(settings);
        } else if (check.problems.some(p => p.tool === 'prog8c' && !p.warning && !p.info) && !settings.compilerPath.trim()) {
            if (!await this.offerDownload())
                return undefined;
            check = await checkTools(settings);
        }

        const blocking = check.problems.filter(p => !p.warning && !p.info);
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
        const check = await checkTools(await this.toolSettings());
        this.log(check);
        // a chosen version not downloaded yet is fetched on the first build, so it's nothing to warn about
        for (const problem of check.problems.filter(p => !p.info && !p.downloadable))
            this.showProblem(problem, vscode.window.showWarningMessage, ['Don\'t Show Again']);
    }

    /** The Check Tools command: what was found, and what's wrong. */
    async checkCommand(): Promise<void> {
        await this.context.globalState.update(quietKey, false);
        const check = await checkTools(await this.toolSettings());
        this.log(check);
        this.output.show(true);
        check.problems = check.problems.filter(p => !p.info); // in the output already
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
            this.output.appendLine(`  ${p.info ? 'note' : p.warning ? 'warning' : 'missing'}: ${p.message}`);
    }

    /** A problem as a message, with buttons to fix it. */
    private async showProblem(problem: ToolProblem, show: (message: string, ...items: string[]) => Thenable<string | undefined>, more: string[]) {
        const fixes: Record<string, [string, () => void][]> = {
            prog8c: problem.downloadable
                ? [
                    ['Download', async () => { const v = await this.chosenVersion(); if (v) await this.downloadVersion(v); }],
                    ['Choose Version', () => this.chooseVersion()],
                ]
                : [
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

/** A URL's text, eg GitHub's API (which wants a User-Agent). */
function fetchText(url: string): Promise<string> {
    return new Promise((resolve, reject) => {
        https.get(url, { headers: { 'User-Agent': 'bitmagic-x16prog8', Accept: 'application/vnd.github+json' } }, response => {
            const status = response.statusCode ?? 0;
            if (status !== 200) {
                response.resume();
                reject(new Error(`HTTP ${status}`));
                return;
            }
            let text = '';
            response.setEncoding('utf8');
            response.on('data', chunk => text += chunk);
            response.on('end', () => resolve(text));
        }).on('error', reject);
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
