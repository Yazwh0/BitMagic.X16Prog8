// The X16 Reference (the BitMagic X16 Documentation extension), if it's installed: Ctrl+F1 on a built program's
// register or ROM routine (cx16.VERA_CTRL, cbm.CHROUT, your own &ubyte or extsub) opens its entry, and hovers show
// it. Without it, nothing here does anything.

import * as vscode from 'vscode';
import { AsmSymbol } from './asmSymbols';
import { DocsTarget, NameAt, docsTarget, nameAt, resolveName, scopeAt } from './docLink';
import { SymbolIndex } from './symbolIndex';

export const docsExtensionId = 'yazwh0.bitmagic-x16documentation';

/** What the X16 Reference knows about something. */
export interface DocEntry {
    name: string;
    summary: string;
    target: { book: string; chapter: string; anchor?: string };
}

/** The parts of the X16 Reference's API used here. */
export interface DocsApi {
    ready(download?: boolean): Promise<boolean>;
    lookup(query: { name: string; kind: 'kernal' }): Promise<DocEntry[]>;
    addressName(address: number): Promise<DocEntry | undefined>;
    hoverMarkdown(entry: DocEntry, options?: { brief?: boolean }): string;
    showLink(target: DocsTarget | DocEntry['target']): string;
    registerLookupProvider?(languageId: string,
        provider: (document: vscode.TextDocument, position: vscode.Position) => Thenable<DocsTarget | DocEntry['target'] | undefined>): vscode.Disposable;
}

let api: DocsApi | undefined;
let provider: vscode.Disposable | undefined;

/** The X16 Reference's API, once it's been found; undefined if it isn't installed. */
export function docsApi(): DocsApi | undefined {
    return api;
}

/** The built symbol at a position, and where its name is. */
export async function symbolAt(index: SymbolIndex, document: vscode.TextDocument, position: vscode.Position):
    Promise<{ symbol: AsmSymbol; at: NameAt } | undefined> {
    const at = nameAt(document.lineAt(position.line).text, position.character);
    if (!at)
        return undefined;
    const lines = document.getText().split(/\r?\n/);
    const symbol = resolveName(at.name, scopeAt(lines, position.line, at.start), await index.finder(document));
    return symbol ? { symbol, at } : undefined;
}

/**
 * The X16 Reference's entry for a symbol, if its docs are downloaded and have one. Undefined when they aren't
 * downloaded: this never starts a download.
 */
export async function findEntry(docs: DocsApi, symbol: AsmSymbol): Promise<DocEntry | undefined> {
    if (!await docs.ready(false))
        return undefined;
    const target = docsTarget(symbol);
    if (!target)
        return undefined;
    return 'address' in target ? docs.addressName(target.address) : (await docs.lookup(target))[0];
}

/** Looks for the X16 Reference now and whenever extensions change, and registers the Ctrl+F1 provider with it. */
export function registerDocs(context: vscode.ExtensionContext, index: SymbolIndex) {
    const connect = async () => {
        const ext = vscode.extensions.getExtension<DocsApi>(docsExtensionId);
        if (!ext) {
            api = undefined;
            provider?.dispose();
            provider = undefined;
            return;
        }
        if (api)
            return;
        try {
            const docs = await ext.activate();
            api = docs;
            provider = docs?.registerLookupProvider?.('prog8', async (document, position) => {
                const found = await symbolAt(index, document, position);
                if (!found || found.symbol.address === undefined)
                    return undefined; // a subroutine is Prog8's, not the X16's: F12 goes to it instead
                // with the docs downloaded, the entry the hover shows; without, the reference finds it once it's
                // downloaded them
                if (await docs.ready(false))
                    return (await findEntry(docs, found.symbol))?.target;
                return docsTarget(found.symbol);
            });
        } catch {
            api = undefined; // it failed to start: carry on without it
        }
    };

    context.subscriptions.push(
        vscode.extensions.onDidChange(connect),
        { dispose: () => provider?.dispose() },
    );
    connect();
}
