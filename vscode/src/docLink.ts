// The name under the cursor in Prog8 source, which symbol of a build it is, and what to show for it in the X16
// Reference (the BitMagic X16 Documentation extension). No vscode dependency, so it can be tested on its own.

import { AsmSymbol, splitComment } from './asmSymbols';

/** A place in the X16 Reference to show: an address, or a name of a kind. As the X16 Reference's ShowTarget. */
export type DocsTarget = { address: number } | { name: string; kind: 'kernal' };

export interface NameAt {
    /** The qualified name up to and including the part under the cursor: cx16 or cx16.VERA_CTRL. */
    name: string;
    /** Where the part under the cursor is on the line. */
    start: number;
    end: number;
}

/** Where the code on a line is: not in a string, a character literal or the comment. */
function codeMask(text: string): boolean[] {
    const mask: boolean[] = new Array(text.length).fill(false);
    let quote: string | undefined;
    for (let i = 0; i < text.length; i++) {
        const c = text[i];
        if (quote) {
            if (c === '\\')
                i++;
            else if (c === quote)
                quote = undefined;
        } else if (c === '"' || c === '\'') {
            quote = c;
        } else if (c === ';') {
            break;
        } else {
            mask[i] = true;
        }
    }
    return mask;
}

/** The name at a character of a line, if there's one there and it's code. */
export function nameAt(text: string, character: number): NameAt | undefined {
    const mask = codeMask(text);
    for (const m of text.matchAll(/[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*/g)) {
        const start = m.index ?? 0;
        const end = start + m[0].length;
        if (character < start || character > end)
            continue;
        if (!mask[start] || (start > 0 && /[$%\w]/.test(text[start - 1])))
            return undefined; // in a comment or string, or the letters of a number ($9F25)

        let partStart = start;
        for (const part of m[0].split('.')) {
            const partEnd = partStart + part.length;
            if (character <= partEnd)
                return { name: text.slice(start, partEnd), start: partStart, end: partEnd };
            partStart = partEnd + 1;
        }
        return undefined;
    }
    return undefined;
}

/**
 * The blocks and subroutines around a position, outermost first: ['main', 'start']. Counts braces in the code,
 * naming a brace by the block (`main {`, `main $4000 {`) or subroutine (`sub start() {`) it opens.
 */
export function scopeAt(lines: string[], line: number, character: number): string[] {
    const stack: (string | undefined)[] = [];
    for (let l = 0; l <= line && l < lines.length; l++) {
        const text = lines[l];
        const mask = codeMask(text);
        const last = l === line ? Math.min(character, text.length) : text.length;
        for (let i = 0; i < last; i++) {
            if (!mask[i])
                continue;
            if (text[i] === '{') {
                const before = text.slice(0, i);
                const sub = /\b(?:sub|asmsub)\s+(\w+)\s*\(/.exec(before);
                const block = stack.length === 0 ? /^\s*(\w+)(?:\s+\$?[0-9a-fA-F]+)?\s*$/.exec(before) : null;
                stack.push(sub?.[1] ?? block?.[1]);
            } else if (text[i] === '}') {
                stack.pop();
            }
        }
    }
    return stack.filter((s): s is string => !!s);
}

/** Whether a source file is a program's main file: it has the main block. */
export function isMainProgram(text: string): boolean {
    return /^[ \t]*main(?:[ \t]+\$?[0-9a-fA-F]+)?[ \t]*\{/m.test(text);
}

/** The symbol a name means where it's used: in the innermost scope that has it, or as written. */
export function resolveName(name: string, scope: string[], find: (name: string) => AsmSymbol | undefined): AsmSymbol | undefined {
    for (let i = scope.length; i > 0; i--) {
        const found = find([...scope.slice(0, i), name].join('.'));
        if (found)
            return found;
    }
    return find(name);
}

/**
 * What to show in the X16 Reference for a symbol: the routine or register at its address. A banked routine's
 * address means nothing without its bank, so that goes by its name.
 */
export function docsTarget(symbol: AsmSymbol): DocsTarget | undefined {
    if (symbol.address === undefined)
        return undefined; // a subroutine: nothing in the X16 Reference
    if (symbol.kind === 'routine' && symbol.bank !== undefined)
        return { name: symbol.name.slice(symbol.name.lastIndexOf('.') + 1), kind: 'kernal' };
    return { address: symbol.address };
}

/** A declaration as a hover shows it: single spaces, none before a (, and without the { that opens its body. */
export function tidyDeclaration(declaration: string): string {
    return declaration.replace(/\{\s*$/, '').replace(/\s+/g, ' ').replace(/ \(/g, '(').trim();
}

/** The most lines of help a hover shows. */
const helpLines = 15;

/**
 * The help a declaration's comments give, from its source: the comment on its line, then for a subroutine the comment
 * lines that start its body (the library's "; ---- prints a string" style), or failing those the comment lines just
 * above it. The ---- the library starts them with is left off.
 * @param line the declaration's line, counting from 1
 */
export function helpAt(lines: string[], line: number): string[] {
    const at = line - 1;
    if (at < 0 || at >= lines.length)
        return [];
    const commentOnly = (l: string) => /^\s*;(.*)$/.exec(l)?.[1];
    // the space after the ; goes, then the ---- and its space, so the lines' indents still line up
    const tidy = (c: string) => c.replace(/^ /, '').replace(/^-+ ?/, '').trimEnd();

    const help: string[] = [];
    const trailing = splitComment(lines[at]).comment;
    if (trailing)
        help.push(tidy(trailing));
    if (/\{\s*(;.*)?$/.test(lines[at]))
        for (let i = at + 1; i < lines.length && help.length < helpLines; i++) {
            const c = commentOnly(lines[i]);
            if (c === undefined)
                break;
            help.push(tidy(c));
        }
    if (!help.length) {
        const above: string[] = [];
        for (let i = at - 1; i >= 0 && above.length < helpLines; i--) {
            const c = commentOnly(lines[i]);
            if (c === undefined)
                break;
            above.unshift(tidy(c));
        }
        help.push(...above);
    }

    // the indent the lines share goes, and blank lines at either end
    const indent = Math.min(...help.filter(h => h.trim()).map(h => /^ */.exec(h)![0].length));
    const out = help.map(h => h.slice(Number.isFinite(indent) ? indent : 0));
    while (out.length && !out[0].trim())
        out.shift();
    while (out.length && !out[out.length - 1].trim())
        out.pop();
    return out;
}

/**
 * The hover's text for a symbol: its declaration, where it is (for a register or ROM routine), and its help: the
 * comments from its source if they could be read, or else the comment on its declaration.
 */
export function hoverText(symbol: AsmSymbol, help?: string[]): { code: string; detail?: string; help: string[] } {
    let detail: string | undefined;
    if (symbol.value !== undefined && (symbol.value < 0 || !Number.isInteger(symbol.value) || /^const\s+float\b/.test(symbol.declaration)))
        detail = `= ${symbol.value}`;
    else if (symbol.value !== undefined)
        detail = `= ${symbol.value} ($${symbol.value.toString(16).toUpperCase().padStart(symbol.value > 0xffff ? 6 : symbol.value > 0xff ? 4 : 2, '0')})`;
    else if (symbol.parameterOf)
        detail = `A parameter of ${symbol.parameterOf}`;
    else if (symbol.address !== undefined) {
        const hex = '$' + symbol.address.toString(16).toUpperCase().padStart(symbol.address > 0xff ? 4 : 2, '0');
        detail = symbol.kind === 'routine'
            ? `ROM routine at ${hex}${symbol.bank !== undefined ? ` in bank ${symbol.bank}` : ''}`
            : `At ${hex}`;
    }
    return { code: tidyDeclaration(symbol.declaration), detail, help: help?.length ? help : symbol.comment ? [symbol.comment] : [] };
}
