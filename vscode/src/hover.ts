// Hovers on a built program's registers and ROM routines (cx16.VERA_CTRL, cbm.CHROUT, your own &ubyte or extsub):
// the declaration and address, and with the X16 Reference installed its entry and a link to it.

import * as vscode from 'vscode';
import { docsTarget, hoverText } from './docLink';
import { docsApi, docsExtensionId, findEntry, symbolAt } from './docs';
import { SymbolIndex } from './symbolIndex';

export function registerHover(index: SymbolIndex): vscode.Disposable {
    return vscode.languages.registerHoverProvider('prog8', {
        provideHover: (document, position) => provideHover(index, document, position),
    });
}

async function provideHover(index: SymbolIndex, document: vscode.TextDocument, position: vscode.Position): Promise<vscode.Hover | undefined> {
    const found = await symbolAt(index, document, position);
    if (!found)
        return undefined;

    const { code, detail } = hoverText(found.symbol);
    const md = new vscode.MarkdownString();
    md.appendCodeblock(code, 'prog8');
    md.appendText(detail);

    if (vscode.extensions.getExtension(docsExtensionId)) {
        const docs = docsApi();
        const key = process.platform === 'darwin' ? 'Cmd+F1' : 'Ctrl+F1';
        try {
            const entry = docs && await findEntry(docs, found.symbol);
            if (entry) {
                md.appendMarkdown('\n\n---\n\n' + docs.hoverMarkdown(entry) + ` (${key})`);
            } else if (docs && !await docs.ready(false)) {
                // not downloaded yet: the link downloads them and opens the entry
                md.appendMarkdown(`\n\n[Open in the X16 Reference](${docs.showLink(docsTarget(found.symbol))}) (${key})`);
            }
        } catch {
            // the reference had a problem: just the declaration, then
        }
        md.isTrusted = { enabledCommands: ['x16docs.show'] };
    }

    const line = position.line;
    return new vscode.Hover(md, new vscode.Range(line, found.at.start, line, found.at.end));
}
