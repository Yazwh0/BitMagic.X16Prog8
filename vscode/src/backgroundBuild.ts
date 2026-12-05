// Compiles programs in the background when one of their files is saved (and a main file when it's opened and
// hasn't been built), so hovers and Ctrl+F1 know new declarations and the Problems view shows the compiler's
// messages. The output goes in the extension's storage, never the build folder a debug session reads; it's compiled
// as F5 would, so F5 copies it rather than compiling again. bitMagicX16Prog8.compileOnSave turns it off.

import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { backgroundFolderFor } from './buildCache';
import { Compiler } from './compiler';
import { isMainProgram } from './docLink';
import { SymbolIndex, pathKey, programFile } from './symbolIndex';

/** How long after a save to wait, so that Save All compiles each program once. */
const delayMs = 500;

/** How F5 compiles a program: its extra arguments, and whether it's optimised. */
export interface BuildSettings {
    args: string[];
    optimise: boolean;
}

export class BackgroundBuilder implements vscode.Disposable {
    private readonly pending = new Map<string, string>();
    private readonly subscriptions: vscode.Disposable[];
    private timer: NodeJS.Timeout | undefined;
    private running: Promise<void> | undefined;
    private current: string | undefined;
    /** Saves and opens still working out what to compile. */
    private readonly changing = new Set<Promise<void>>();

    /**
     * @param folder where the builds go, one folder per program
     * @param settingsFor how F5 would compile a program
     */
    constructor(private readonly compiler: Compiler, private readonly index: SymbolIndex, private readonly folder: string,
        private readonly settingsFor: (program: string) => BuildSettings) {
        this.subscriptions = [
            vscode.workspace.onDidSaveTextDocument(d => this.track(this.changed(d, true))),
            vscode.workspace.onDidOpenTextDocument(d => this.track(this.changed(d, false))),
        ];
        for (const d of vscode.workspace.textDocuments)
            this.track(this.changed(d, false));
    }

    dispose() {
        clearTimeout(this.timer);
        this.pending.clear();
        vscode.Disposable.from(...this.subscriptions).dispose();
    }

    private static enabled(): boolean {
        return vscode.workspace.getConfiguration('bitMagicX16Prog8').get<boolean>('compileOnSave', true);
    }

    /** Where a program's background build goes. */
    folderFor(program: string): string {
        return backgroundFolderFor(this.folder, program);
    }

    /**
     * Waits for a program's background compile, if one's waiting or under way (starting it now if it's waiting),
     * so F5 can use it rather than compiling at the same time.
     */
    async waitFor(program: string): Promise<void> {
        // F5 has just saved everything: let those saves say what they'll compile
        await new Promise(resolve => setImmediate(resolve));
        await Promise.all(this.changing);
        const key = pathKey(program);
        if (this.pending.has(key) && !this.running) {
            clearTimeout(this.timer);
            this.run();
        }
        while (this.running && (this.pending.has(key) || this.current === key))
            await this.running;
    }

    private track(change: Promise<void>) {
        this.changing.add(change);
        change.catch(() => { /* nothing to compile, then */ }).finally(() => this.changing.delete(change));
    }

    /** A Prog8 file saved, or opened: compile what uses it (on opening, only if nothing's been built yet). */
    private async changed(document: vscode.TextDocument, saved: boolean) {
        if (document.languageId !== 'prog8' || document.uri.scheme !== 'file' || !BackgroundBuilder.enabled())
            return;
        const programs = await this.index.programsUsing(document.uri.fsPath);
        if (!saved && programs.length)
            return;
        if (isMainProgram(document.getText()))
            programs.push(document.uri.fsPath);
        for (const program of programs)
            this.pending.set(pathKey(program), program);
        if (this.pending.size && !this.running) {
            clearTimeout(this.timer);
            this.timer = setTimeout(() => this.run(), delayMs);
        }
    }

    /** Compiles what's waiting, one at a time, including what's saved meanwhile. */
    private run(): Promise<void> {
        this.running ??= (async () => {
            await Promise.resolve(); // so running is set before the finally below clears it
            try {
                while (this.pending.size) {
                    const [key, program] = this.pending.entries().next().value!;
                    this.pending.delete(key);
                    this.current = key;
                    await this.compile(program);
                }
            } finally {
                this.current = undefined;
                this.running = undefined;
            }
        })();
        return this.running;
    }

    private async compile(program: string) {
        const folder = this.folderFor(program);
        try {
            fs.mkdirSync(folder, { recursive: true });
            fs.writeFileSync(path.join(folder, programFile), JSON.stringify({ program }));
            const settings = this.settingsFor(program);
            await this.compiler.compileInBackground(program, folder, settings.args, settings.optimise);
        } catch {
            // the next save tries again
        }
    }
}
