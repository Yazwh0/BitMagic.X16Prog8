import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import * as crypto from 'crypto';
import { Prog8LaunchConfiguration, bitMagicConfiguration, buildProject, debugModeAssembly, isSource, outputFolderFor, parseJsonWithComments } from './launch';
import { Compiler } from './compiler';
import { LiveMonitor } from './live';
import { ScreenPanel } from './screen';
import { writeProject } from './template';
import { SymbolIndex, pathKey } from './symbolIndex';
import { BackgroundBuilder, BuildSettings } from './backgroundBuild';
import { registerDocs } from './docs';
import { registerDefinition, registerHover } from './hover';

let output: vscode.OutputChannel;
let compiler: Compiler;
let builder: BackgroundBuilder;

export function activate(context: vscode.ExtensionContext) {
    output = vscode.window.createOutputChannel('X16 Prog8');
    compiler = new Compiler(context, output);

    // BitMagic only checks for a new X16D when it activates, and on its own it wouldn't until a debug session
    // starts, by when the old X16D is already running. So wake it up now.
    vscode.extensions.getExtension('yazwh0.bitmagic')?.activate().then(undefined, e => output.appendLine(`Couldn't start the BitMagic extension: ${e}`));

    const live = new LiveMonitor();
    const screen = new ScreenPanel(output);
    const backgroundFolder = path.join((context.storageUri ?? context.globalStorageUri).fsPath, 'background');
    const symbols = new SymbolIndex(backgroundFolder, () => compiler.libraryFolderQuietly());

    context.subscriptions.push(
        output,
        compiler,
        live,
        screen,
        symbols,
        registerHover(symbols),
        registerDefinition(symbols),
        vscode.window.registerWebviewViewProvider(LiveMonitor.viewId, live),
        vscode.debug.registerDebugConfigurationProvider('prog8', new Prog8ConfigurationProvider(context)),
        vscode.debug.registerDebugConfigurationProvider('prog8', new DynamicConfigurationProvider(), vscode.DebugConfigurationProviderTriggerKind.Dynamic),
        vscode.commands.registerCommand('x16prog8.debugFile', (uri?: vscode.Uri) => startFile(uri, false)),
        vscode.commands.registerCommand('x16prog8.runFile', (uri?: vscode.Uri) => startFile(uri, true)),
        vscode.commands.registerCommand('x16prog8.compileFile', (uri?: vscode.Uri) => compileFile(uri)),
        vscode.commands.registerCommand('x16prog8.showScreen', () => screen.show()),
        vscode.commands.registerCommand('x16prog8.createProject', createProject),
        vscode.commands.registerCommand('x16prog8.checkTools', () => compiler.checkCommand()),
        vscode.commands.registerCommand('x16prog8.chooseVersion', () => compiler.chooseVersion()),
        vscode.workspace.onDidChangeConfiguration(e => {
            if (e.affectsConfiguration('bitMagicX16Prog8.prog8Version') || e.affectsConfiguration('bitMagicX16Prog8.prog8VersionOther'))
                compiler.settingsChanged().catch(err => output.appendLine(`Couldn't get the Prog8 version: ${err}`));
        }),
    );

    // with the X16 Reference installed, Ctrl+F1 on a register or ROM routine opens its entry
    registerDocs(context, symbols);

    // compile when a file's saved, so hovers know new declarations (bitMagicX16Prog8.compileOnSave)
    builder = new BackgroundBuilder(compiler, symbols, backgroundFolder, backgroundSettings);
    context.subscriptions.push(builder);

    // say now if a tool a build needs is missing, rather than at the first F5; only in a Prog8 workspace
    // (it's activated by one, or by a .p8 file being opened)
    compiler.checkOnStartup().catch(e => output.appendLine(`Couldn't check the tools: ${e}`));
}

export function deactivate() {
}

function currentFile(uri: vscode.Uri | undefined): vscode.Uri | undefined {
    return uri ?? vscode.window.activeTextEditor?.document.uri;
}

async function startFile(uri: vscode.Uri | undefined, noDebug: boolean) {
    const file = currentFile(uri);
    if (!file)
        return;

    await vscode.workspace.saveAll(false);
    await vscode.debug.startDebugging(vscode.workspace.getWorkspaceFolder(file), {
        type: 'prog8',
        request: 'launch',
        name: `Debug ${path.basename(file.fsPath)}`,
        program: file.fsPath,
    }, { noDebug });
}

async function compileFile(uri: vscode.Uri | undefined) {
    const file = currentFile(uri);
    if (!file || !isSource(file.fsPath))
        return;

    await vscode.workspace.saveAll(false);
    const folder = outputFolderFor(file.fsPath);
    const result = await compiler.compile(file.fsPath, folder, compilerArgs([]), optimiseSetting(undefined));
    if (result)
        vscode.window.setStatusBarMessage(`Prog8: built ${path.relative(path.dirname(file.fsPath), result.prg)}`, 5000);
}

/** The setting's compiler arguments, then the launch configuration's. */
function compilerArgs(fromConfig: string[] | undefined): string[] {
    return [...vscode.workspace.getConfiguration('bitMagicX16Prog8').get<string[]>('compilerArgs', []), ...(fromConfig ?? [])];
}

/**
 * How F5 would compile a program, for its background build: with the settings, and a launch configuration for the
 * program if there is one.
 */
function backgroundSettings(program: string): BuildSettings {
    const folder = vscode.workspace.getWorkspaceFolder(vscode.Uri.file(program))?.uri.fsPath;
    const configurations = vscode.workspace.getConfiguration('launch', folder ? vscode.Uri.file(folder) : undefined).get<any[]>('configurations', []);
    const resolve = (p: string) => {
        const substituted = p.replace(/\$\{workspaceFolder\}/g, folder ?? '');
        return path.isAbsolute(substituted) || !folder ? substituted : path.join(folder, substituted);
    };
    const match = configurations.find(c => c?.type === 'prog8' && typeof c.program === 'string' && pathKey(resolve(c.program)) === pathKey(program));
    return {
        args: compilerArgs(Array.isArray(match?.compilerArgs) ? match.compilerArgs : undefined),
        optimise: optimiseSetting(typeof match?.optimise === 'boolean' ? match.optimise : undefined),
    };
}

function optimiseSetting(fromConfig: boolean | undefined): boolean {
    return fromConfig ?? vscode.workspace.getConfiguration('bitMagicX16Prog8').get<boolean>('optimise', false);
}

/** Writes a starter project into a folder the user picks, then opens it. */
async function createProject() {
    const picked = await vscode.window.showOpenDialog({ canSelectFolders: true, canSelectFiles: false, openLabel: 'Create X16 Prog8 project here' });
    if (!picked || picked.length === 0)
        return;

    const folder = picked[0].fsPath;
    try {
        const { skipped } = writeProject(folder);
        if (skipped.length > 0)
            vscode.window.showWarningMessage(`X16 Prog8: ${skipped.join(' and ')} ${skipped.length > 1 ? 'were' : 'was'} already there, so left as it was.`);
    } catch (e: any) {
        vscode.window.showErrorMessage(`X16 Prog8: couldn't create the project: ${e.message}`);
        return;
    }

    await vscode.commands.executeCommand('vscode.openFolder', vscode.Uri.file(folder), { forceNewWindow: !!vscode.workspace.workspaceFolders?.length });
}

/** Offers "Debug <file>" for open Prog8 files in the Run and Debug picker. */
class DynamicConfigurationProvider implements vscode.DebugConfigurationProvider {
    provideDebugConfigurations(): vscode.DebugConfiguration[] {
        return vscode.workspace.textDocuments
            .filter(d => isSource(d.fileName) && !d.isUntitled)
            .map(d => ({ type: 'prog8', request: 'launch', name: `Debug ${path.basename(d.fileName)} on the X16`, program: d.fileName }));
    }
}

class Prog8ConfigurationProvider implements vscode.DebugConfigurationProvider {
    constructor(private readonly context: vscode.ExtensionContext) {
    }

    resolveDebugConfiguration(_folder: vscode.WorkspaceFolder | undefined, config: vscode.DebugConfiguration): vscode.DebugConfiguration | undefined {
        // F5 with no launch.json, from a Prog8 file: debug it
        if (!config.type && !config.request && !config.name) {
            const editor = vscode.window.activeTextEditor;
            if (!editor || !isSource(editor.document.fileName))
                return config;
            return { type: 'prog8', request: 'launch', name: 'Debug Prog8 on the X16', program: editor.document.fileName };
        }
        return config;
    }

    async resolveDebugConfigurationWithSubstitutedVariables(folder: vscode.WorkspaceFolder | undefined, config: vscode.DebugConfiguration): Promise<vscode.DebugConfiguration | undefined> {
        const p8 = config as vscode.DebugConfiguration & Prog8LaunchConfiguration;

        if (!p8.program || !fs.existsSync(p8.program)) {
            vscode.window.showErrorMessage(`X16 Prog8: the program '${p8.program ?? ''}' doesn't exist.`);
            return undefined;
        }

        const workspaceFolder = folder?.uri.fsPath ?? path.dirname(p8.program);
        const resolve = (p: string) => path.isAbsolute(p) ? p : path.join(workspaceFolder, p);
        const program = resolve(p8.program);

        // Prog8 source is compiled first; a .prg is used as it is, with the files the build left next to it
        let prg = program;
        let tools = undefined;
        if (isSource(program)) {
            const outputFolder = outputFolderFor(program, p8.outputFolder ? resolve(p8.outputFolder) : undefined);
            prg = path.join(outputFolder, path.basename(program, path.extname(program)) + '.prg');
            if (p8.compile !== false) {
                await vscode.workspace.saveAll(false);
                // a build that's still current, or the one made when the files were saved, saves compiling again
                await builder.waitFor(program);
                const result = await compiler.compileIfChanged(program, outputFolder, compilerArgs(p8.compilerArgs), optimiseSetting(p8.optimise), builder.folderFor(program));
                if (!result)
                    return undefined;
                tools = result.tools;
            } else if (!fs.existsSync(prg)) {
                vscode.window.showErrorMessage(`X16 Prog8: there's no '${prg}' and compile is false.`);
                return undefined;
            }
        }

        const vars = prg.replace(/\.prg$/i, '.p8vars');
        if (!fs.existsSync(vars)) {
            vscode.window.showErrorMessage(`X16 Prog8: there's no '${path.basename(vars)}' next to the program. Debug the .p8 file so the extension builds it, as the debugger needs prog8c's variables dump.`);
            return undefined;
        }

        // 64tass, for the listing the debugger makes, and the library's sources, to step into
        tools ??= await compiler.findTools();
        const libraryFolder = tools ? await compiler.libraryFolder(tools) : undefined;

        const assembly = debugModeAssembly(vscode.workspace.getConfiguration().get<string>('bitMagicX16Prog8.debugModePath'), this.context.extensionPath);
        if (!fs.existsSync(assembly)) {
            vscode.window.showErrorMessage(`X16 Prog8: the debugger isn't at '${assembly}'. Reinstall the extension, or check bitMagicX16Prog8.debugModePath.`);
            return undefined;
        }

        let baseProject: any;
        let projectFolder: string | undefined;
        if (p8.project) {
            const projectPath = resolve(p8.project);
            try {
                baseProject = parseJsonWithComments(fs.readFileSync(projectPath, 'utf8'));
                projectFolder = path.dirname(projectPath);
            } catch (e: any) {
                vscode.window.showErrorMessage(`X16 Prog8: couldn't read '${projectPath}': ${e.message}`);
                return undefined;
            }
        }

        const stepIntoLibrary = p8.stepIntoLibrary ?? vscode.workspace.getConfiguration('bitMagicX16Prog8').get<boolean>('stepIntoLibrary', false);
        const project = buildProject(
            {
                ...p8,
                program,
                stepIntoLibrary,
                romFile: p8.romFile ? resolve(p8.romFile) : undefined,
                sourceFolder: p8.sourceFolder ? resolve(p8.sourceFolder) : undefined,
            },
            prg, assembly, { libraryFolder, tass64: tools?.tass64 }, baseProject, projectFolder);

        // the project goes in the extension's storage, named for the program so each has its own
        const storage = (this.context.storageUri ?? this.context.globalStorageUri).fsPath;
        fs.mkdirSync(storage, { recursive: true });
        const hash = crypto.createHash('sha1').update(path.resolve(program).toLowerCase()).digest('hex').slice(0, 12);
        const projectFile = path.join(storage, `${path.basename(program, path.extname(program))}-${hash}.json`);
        fs.writeFileSync(projectFile, JSON.stringify(project, null, 4));

        output.appendLine(`Debugging ${prg} (project ${projectFile})`);

        // BitMagic's adapter runs X16D, which loads the Prog8 debug mode from the project
        return bitMagicConfiguration(config.name ?? 'Debug Prog8 on the X16', projectFile, workspaceFolder);
    }
}
