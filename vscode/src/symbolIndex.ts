// The symbols of the programs built in the workspace, from the .asm files Prog8 wrote: the build folders' and the
// background builds' (backgroundBuild.ts). Read again only when one has changed.

import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { AsmSymbol, addParameters, asmSources, isProg8Asm, parseAsmSymbols, parseVarsDump } from './asmSymbols';
import { helpAt } from './docLink';
import { outputFolderFor } from './launch';

interface Parsed {
    mtimeMs: number;
    symbols: Map<string, AsmSymbol>;
    /** The main file, where it's known. */
    program?: string;
    /** The program's own source files, as keys. */
    sources: Set<string>;
}

/** A path to compare with others: Windows' paths are the same whatever their case. */
export function pathKey(file: string): string {
    const normal = path.normalize(file);
    return process.platform === 'win32' ? normal.toLowerCase() : normal;
}

/** How a build names the library's files: library:/prog8lib/cx16/textio.p8. */
const libraryPrefix = 'library:/prog8lib/';

/** The file a background build records its program in, next to its .asm. */
export const programFile = 'program.json';

export class SymbolIndex implements vscode.Disposable {
    /** The .asm files in the workspace; whether each is Prog8's is found when it's read. */
    private readonly files = new Set<string>();
    private readonly parsed = new Map<string, Parsed>();
    private readonly watcher: vscode.FileSystemWatcher;
    private found: Promise<void> | undefined;

    /** Source files read for their comments, kept until they change. */
    private readonly texts = new Map<string, { mtimeMs: number; lines: string[] }>();

    /**
     * @param backgroundFolder where the background builds go, one folder each
     * @param libraryFolder the folder prog8c -libdump wrote the library's sources into, if it can be had
     */
    constructor(private readonly backgroundFolder: string, private readonly libraryFolder: () => Promise<string | undefined>) {
        this.watcher = vscode.workspace.createFileSystemWatcher('**/*.asm');
        this.watcher.onDidCreate(uri => this.files.add(uri.fsPath));
        this.watcher.onDidDelete(uri => {
            this.files.delete(uri.fsPath);
            this.parsed.delete(uri.fsPath);
        });
    }

    dispose() {
        this.watcher.dispose();
    }

    /** Finds the workspace's .asm files, the first time it's asked. */
    private findFiles(): Promise<void> {
        this.found ??= Promise.resolve(vscode.workspace.findFiles('**/*.asm', '**/node_modules/**')).then(
            uris => { for (const uri of uris) this.files.add(uri.fsPath); },
            () => { /* no workspace: just the build folder next to the document */ });
        return this.found;
    }

    /** A background build's main file, from what it recorded. */
    private static recordedProgram(folder: string): string | undefined {
        try {
            const program = JSON.parse(fs.readFileSync(path.join(folder, programFile), 'utf8')).program;
            return typeof program === 'string' ? program : undefined;
        } catch {
            return undefined;
        }
    }

    /** A build folder's main file: the .p8 the .asm is named after, next to the build folder. */
    private static guessedProgram(file: string): string | undefined {
        const program = path.join(path.dirname(path.dirname(file)), path.basename(file, path.extname(file)) + '.p8');
        return fs.existsSync(program) ? program : undefined;
    }

    /** A file's symbols, read again if it's changed; undefined if it's gone or isn't Prog8's. */
    private read(file: string, background: boolean): Parsed | undefined {
        let mtimeMs: number;
        try {
            mtimeMs = fs.statSync(file).mtimeMs;
        } catch {
            this.parsed.delete(file);
            return undefined;
        }
        const cached = this.parsed.get(file);
        if (cached?.mtimeMs === mtimeMs)
            return cached;
        try {
            const text = fs.readFileSync(file, 'utf8');
            if (!isProg8Asm(text)) {
                const parsed = { mtimeMs, symbols: new Map(), sources: new Set<string>() };
                this.parsed.set(file, parsed);
                return parsed;
            }
            const program = background ? SymbolIndex.recordedProgram(path.dirname(file)) : SymbolIndex.guessedProgram(file);
            if (background && (!program || !fs.existsSync(program)))
                return undefined; // a program that's since gone
            const root = program ? path.dirname(program) : path.dirname(path.dirname(file));
            const sources = new Set(asmSources(text).map(s => pathKey(path.resolve(root, s))));
            const symbols = parseAsmSymbols(text);
            // the parameters' types are in the variables dump beside it, if the extension made the build
            try {
                addParameters(symbols, parseVarsDump(fs.readFileSync(file.replace(/\.asm$/i, '.p8vars'), 'utf8')));
            } catch {
                // no dump: no parameters
            }
            // the program's own files are relative to its main file's folder; the library's stay as they are
            for (const symbol of symbols.values())
                if (symbol.source && !symbol.source.file.startsWith(libraryPrefix))
                    symbol.source = { ...symbol.source, file: path.resolve(root, symbol.source.file) };
            const parsed = { mtimeMs, symbols, program, sources };
            this.parsed.set(file, parsed);
            return parsed;
        } catch {
            return undefined;
        }
    }

    /** Every build: the workspace's, the background ones, and the build folder next to a document. */
    private async builds(document?: vscode.Uri): Promise<Parsed[]> {
        await this.findFiles();
        const files = new Map<string, boolean>([...this.files].map(f => [f, false]));
        const addFolder = (folder: string, background: boolean) => {
            try {
                for (const f of fs.readdirSync(folder))
                    if (f.toLowerCase().endsWith('.asm'))
                        files.set(path.join(folder, f), background);
            } catch {
                // not there
            }
        };
        if (document?.scheme === 'file')
            addFolder(outputFolderFor(document.fsPath), false);
        try {
            for (const f of fs.readdirSync(this.backgroundFolder))
                addFolder(path.join(this.backgroundFolder, f), true);
        } catch {
            // no background builds yet
        }
        return [...files].map(([f, background]) => this.read(f, background))
            .filter((p): p is Parsed => !!p && p.symbols.size > 0)
            .sort((a, b) => b.mtimeMs - a.mtimeMs);
    }

    /**
     * Where a symbol is declared, as a file here and a line (from 1): the program's own files as they are, the
     * library's in the folder prog8c -libdump wrote. Undefined if that can't be found.
     */
    async location(symbol: AsmSymbol): Promise<{ file: string; line: number } | undefined> {
        if (!symbol.source)
            return undefined;
        let file = symbol.source.file;
        if (file.startsWith(libraryPrefix)) {
            const folder = await this.libraryFolder();
            if (!folder)
                return undefined;
            // -libdump writes it as prog8lib-<version>/...
            const dumped = fs.readdirSync(folder).find(f => f.startsWith('prog8lib'));
            if (!dumped)
                return undefined;
            file = path.join(folder, dumped, ...file.slice(libraryPrefix.length).split('/'));
        }
        return fs.existsSync(file) ? { file, line: symbol.source.line } : undefined;
    }

    /** The help a symbol's comments give in its source, or undefined if the source can't be read. */
    async help(symbol: AsmSymbol): Promise<string[] | undefined> {
        const at = await this.location(symbol);
        if (!at)
            return undefined;
        try {
            const mtimeMs = fs.statSync(at.file).mtimeMs;
            let text = this.texts.get(at.file);
            if (text?.mtimeMs !== mtimeMs) {
                text = { mtimeMs, lines: fs.readFileSync(at.file, 'utf8').split(/\r?\n/) };
                this.texts.set(at.file, text);
            }
            return helpAt(text.lines, at.line);
        } catch {
            return undefined;
        }
    }

    /** The main files of the programs that use a source file, from their builds. */
    async programsUsing(file: string): Promise<string[]> {
        const key = pathKey(file);
        const programs = new Map<string, string>();
        for (const build of await this.builds())
            if (build.program && build.sources.has(key))
                programs.set(pathKey(build.program), build.program);
        return [...programs.values()];
    }

    /**
     * Finds a symbol for a document: in the builds of the programs that use it, or if none does yet, in every build.
     * The most recent build wins when two have the same name.
     */
    async finder(document: vscode.TextDocument): Promise<(name: string) => AsmSymbol | undefined> {
        const all = await this.builds(document.uri);
        const key = pathKey(document.uri.fsPath);
        const using = all.filter(b => b.sources.has(key));
        const builds = using.length ? using : all;
        return name => {
            for (const build of builds) {
                const found = build.symbols.get(name);
                if (found)
                    return found;
            }
            return undefined;
        };
    }
}
