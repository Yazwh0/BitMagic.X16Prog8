// Hovers on a built program's subroutines, registers and ROM routines (txt.print, cx16.VERA_CTRL, cbm.CHROUT, your
// own sub, &ubyte or extsub): the declaration, where it is, and the help its source's comments give; for a register or
// ROM routine, with the X16 Reference installed, its entry and a link to it.

import * as vscode from 'vscode';
import { docsTarget, hoverText } from './docLink';
import { docsApi, docsExtensionId, findEntry, symbolAt } from './docs';
import { SymbolIndex } from './symbolIndex';

export function registerHover(index: SymbolIndex): vscode.Disposable {
    return vscode.languages.registerHoverProvider('prog8', {
        provideHover: (document, position) => provideHover(index, document, position),
    });
}

/**
 * Go to Definition (F12, Ctrl+click) on a built program's subroutine, register or ROM routine: your own file and
 * line, or the library's declaration in the sources prog8c -libdump wrote.
 */
export function registerDefinition(index: SymbolIndex): vscode.Disposable {
    return vscode.languages.registerDefinitionProvider('prog8', {
        provideDefinition: async (document, position) => {
            const found = await symbolAt(index, document, position);
            const at = found && await index.location(found.symbol);
            return at ? new vscode.Location(vscode.Uri.file(at.file), new vscode.Position(Math.max(0, at.line - 1), 0)) : undefined;
        },
    });
}

/** Text for Markdown, as it is: the characters Markdown would act on escaped. */
function escape(text: string): string {
    return text.replace(/([\\`*_{}\[\]<>()#+\-.!|~])/g, '\\$1');
}

async function provideHover(index: SymbolIndex, document: vscode.TextDocument, position: vscode.Position): Promise<vscode.Hover | undefined> {
    const found = await symbolAt(index, document, position);
    if (!found)
        return undefined;

    const { code, detail, help } = hoverText(found.symbol, await index.help(found.symbol));
    const md = new vscode.MarkdownString();
    md.appendCodeblock(code, 'prog8');
    const text = [detail, ...help].filter((l): l is string => l !== undefined);
    if (text.length)
        // each line as it is: the comments are laid out by hand, so keep their line breaks and indents
        md.appendMarkdown(text.map(l => escape(l).replace(/^ +/, s => '&nbsp;'.repeat(s.length))).join('  \n'));

    const target = docsTarget(found.symbol);
    if (target && vscode.extensions.getExtension(docsExtensionId)) {
        const docs = docsApi();
        const key = process.platform === 'darwin' ? 'Cmd+F1' : 'Ctrl+F1';
        try {
            const entry = docs && await findEntry(docs, found.symbol);
            if (entry) {
                md.appendMarkdown('\n\n---\n\n' + docs.hoverMarkdown(entry) + ` (${key})`);
            } else if (docs && !await docs.ready(false)) {
                // not downloaded yet: the link downloads them and opens the entry
                md.appendMarkdown(`\n\n[Open in the X16 Reference](${docs.showLink(target)}) (${key})`);
            }
        } catch {
            // the reference had a problem: just the declaration, then
        }
        md.isTrusted = { enabledCommands: ['x16docs.show'] };
    }

    const line = position.line;
    return new vscode.Hover(md, new vscode.Range(line, found.at.start, line, found.at.end));
}
