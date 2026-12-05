// Turns a prog8 launch configuration into the compile step and the BitMagic X16D project that runs it.
// No vscode dependency, so it can be tested on its own.
import * as path from 'path';

export interface Prog8LaunchConfiguration {
    /** The .p8 or .prg; the project file's source if not given. */
    program?: string;
    compile?: boolean;
    compilerArgs?: string[];
    optimise?: boolean;
    outputFolder?: string;
    project?: string;
    stopOnEntry?: boolean;
    run?: boolean;
    onProgramEnd?: 'ready' | 'terminate';
    renderOnStop?: boolean;
    romFile?: string;
    sourceFolder?: string;
    stepIntoLibrary?: boolean;
    breakpointDirectives?: boolean;
}

/** The settings the debug mode reads, see Prog8Settings.cs. */
export interface DebugModeSettings {
    program: string;
    run: boolean;
    stopOnEntry: boolean;
    onProgramEnd: string;
    renderOnStop: boolean;
    stepIntoLibrary: boolean;
    breakpointDirectives: boolean;
    sourceFolder?: string;
    libraryFolder?: string;
    tass64?: string;
}

/** Whether the program is Prog8 source to compile, rather than a .prg already built. */
export function isSource(program: string): boolean {
    return /\.p8$/i.test(program);
}

/** Where a program's .prg goes: outputFolder, or a build folder next to it. */
export function outputPrg(program: string, outputFolder?: string): string {
    return path.join(outputFolderFor(program, outputFolder), path.basename(program, path.extname(program)) + '.prg');
}

export function outputFolderFor(program: string, outputFolder?: string): string {
    return outputFolder && outputFolder.trim().length > 0 ? outputFolder : path.join(path.dirname(program), 'build');
}

/**
 * prog8c's arguments for a debug build: the X16, the variables dump the debugger reads types from, the
 * assembler listing (its first lines say how 64tass was run), and -noopt unless <paramref name="optimise"/>
 * (optimised code inlines subroutines and loses lines, so it's harder to follow).
 * @param source the main module, as given to the compiler (relative to where it runs)
 */
export function compilerArguments(source: string, outputFolder: string, extra: string[] = [], optimise = false): string[] {
    const args = ['-target', 'cx16', '-plaintext', '-quiet', '-dumpvars', '-asmlist', '-out', outputFolder];
    if (!optimise && !extra.includes('-noopt'))
        args.push('-noopt');
    args.push(...extra, source);
    return args;
}

/** How prog8c is run: a jar with java, or an executable launcher. */
export function compilerCommand(prog8c: string, java: string | undefined, args: string[]): { exe: string; args: string[] } {
    if (/\.jar$/i.test(prog8c))
        return { exe: java ?? 'java', args: ['-jar', prog8c, ...args] };
    return { exe: prog8c, args };
}

export const dumpMarker = '---- VARIABLES DUMP ----';

/**
 * What the debugger keeps of prog8c's output: the variables dump (the end of stdout), with the folder the
 * compiler ran in first, as the source paths in the .asm are relative to it. See VarsDump.cs.
 */
export function varsFile(stdout: string, workingDirectory: string): string | undefined {
    const at = stdout.indexOf(dumpMarker);
    if (at < 0)
        return undefined;
    return `# cwd: ${workingDirectory}\n${stdout.slice(at)}`;
}

/** The compiler's messages, without the variables dump. */
export function compilerMessages(stdout: string, stderr: string): string {
    const at = stdout.indexOf(dumpMarker);
    return ((at < 0 ? stdout : stdout.slice(0, at)) + stderr).trim();
}

export interface CompilerMessage {
    file: string;
    line: number;
    column: number;
    severity: 'error' | 'warning' | 'info';
    message: string;
}

/** Prog8's messages, eg <c>ERROR file:///C:/x/main.p8:5:9: undefined symbol: y</c>. */
export function parseCompilerOutput(output: string): CompilerMessage[] {
    const messages: CompilerMessage[] = [];
    for (const line of output.split(/\r?\n/)) {
        const m = line.match(/^(ERROR|WARN|WARNING|INFO)\s+(\S+?):(\d+):(\d+):\s*(.*)$/);
        if (!m)
            continue;
        messages.push({
            file: fileFromUri(m[2]),
            line: Number(m[3]),
            column: Number(m[4]),
            severity: m[1] === 'ERROR' ? 'error' : m[1] === 'INFO' ? 'info' : 'warning',
            message: m[5].trim(),
        });
    }
    return messages;
}

/** A file:/// URI (or a plain path) as a path. */
export function fileFromUri(uri: string): string {
    if (!uri.startsWith('file:'))
        return uri;
    let p = decodeURIComponent(uri.replace(/^file:\/*/, ''));
    // file:///C:/x on Windows, file:///home/x elsewhere
    if (!/^[A-Za-z]:/.test(p))
        p = '/' + p;
    return path.normalize(p);
}

/**
 * Builds the X16D project: the user's project if they gave one, otherwise a minimal one, with its
 * debugMode set to the Prog8 debug mode for the .prg.
 * @param baseProject the parsed contents of config.project, if there is one
 * @param projectFolder where config.project is, as relative paths in it are from there
 */
export function buildProject(config: Prog8LaunchConfiguration, prg: string, debugModeAssembly: string,
    tools: { libraryFolder?: string; tass64?: string } = {}, baseProject?: any, projectFolder?: string): any {
    const project: any = baseProject ? { ...baseProject } : {};

    // the debug mode does its own loading and stepping, so X16D shouldn't stop at the reset vector
    // or write an AUTOBOOT.X16 for a program that isn't there
    project.startStepping = false;
    project.autobootRun = false;

    if (baseProject && projectFolder && !project.basePath)
        project.basePath = projectFolder;

    if (config.romFile)
        project.romFile = config.romFile;

    const settings: DebugModeSettings = {
        program: path.resolve(prg),
        run: config.run ?? true,
        stopOnEntry: config.stopOnEntry ?? false,
        onProgramEnd: config.onProgramEnd ?? 'ready',
        renderOnStop: config.renderOnStop ?? true,
        stepIntoLibrary: config.stepIntoLibrary ?? false,
        breakpointDirectives: config.breakpointDirectives ?? true,
    };
    if (config.sourceFolder)
        settings.sourceFolder = path.resolve(config.sourceFolder);
    if (tools.libraryFolder)
        settings.libraryFolder = tools.libraryFolder;
    if (tools.tass64)
        settings.tass64 = tools.tass64;

    project.debugMode = { assembly: debugModeAssembly, settings };
    return project;
}

/** The bmasm configuration BitMagic's own debug adapter is started with. */
export function bitMagicConfiguration(name: string, projectFile: string, workspaceFolder: string): any {
    return {
        type: 'bmasm',
        request: 'launch',
        name,
        program: projectFile,
        cwd: workspaceFolder,
        stopOnEntry: false,
        debugArgs: [],
        x16prog8: true,
    };
}

/** Parses JSON with comments and trailing commas, as project.json files are allowed to have. */
export function parseJsonWithComments(text: string): any {
    let result = '';
    let inString = false;
    for (let i = 0; i < text.length; i++) {
        const c = text[i];
        const next = text[i + 1];

        if (inString) {
            result += c;
            if (c === '\\') {
                result += next ?? '';
                i++;
            } else if (c === '"') {
                inString = false;
            }
            continue;
        }

        if (c === '"') {
            inString = true;
            result += c;
        } else if (c === '/' && next === '/') {
            while (i < text.length && text[i] !== '\n')
                i++;
            result += '\n';
        } else if (c === '/' && next === '*') {
            i += 2;
            while (i < text.length && !(text[i] === '*' && text[i + 1] === '/'))
                i++;
            i++;
        } else {
            result += c;
        }
    }

    result = result.replace(/,(\s*[}\]])/g, '$1');
    return JSON.parse(result);
}

/** Where the debug mode assembly is, from the setting (a dll or the folder it's in) or the extension. */
export function debugModeAssembly(setting: string | undefined, extensionPath: string): string {
    const name = 'BitMagic.X16Prog8.Debugger.dll';
    if (setting && setting.trim().length > 0)
        return setting.toLowerCase().endsWith('.dll') ? setting : path.join(setting, name);
    return path.join(extensionPath, 'debugmode', name);
}
