import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import { AsmSymbol } from '../asmSymbols';
import { docsTarget, hoverText, isMainProgram, nameAt, resolveName, scopeAt } from '../docLink';

function symbol(name: string, kind: AsmSymbol['kind'], address: number, bank?: number): AsmSymbol {
    return { name, kind, address, bank, declaration: '' };
}

test('the name under the cursor, up to the part it\'s on', () => {
    const line = '        cx16.VERA_CTRL = 0';
    assert.deepEqual(nameAt(line, 15), { name: 'cx16.VERA_CTRL', start: 13, end: 22 });
    assert.deepEqual(nameAt(line, 22), { name: 'cx16.VERA_CTRL', start: 13, end: 22 });
    assert.deepEqual(nameAt(line, 9), { name: 'cx16', start: 8, end: 12 });
    assert.equal(nameAt(line, 2), undefined);
});

test('a call\'s name', () => {
    assert.deepEqual(nameAt('cbm.CHROUT(\'a\')', 6), { name: 'cbm.CHROUT', start: 4, end: 10 });
});

test('not in comments, strings or numbers', () => {
    assert.equal(nameAt('x = 1  ; cx16.VERA_CTRL', 15), undefined);
    assert.equal(nameAt('txt.print("cx16.VERA_CTRL")', 15), undefined);
    assert.equal(nameAt('x = $9F25', 7), undefined);
    assert.equal(nameAt('x = %1010', 7), undefined);
});

test('the scope is the blocks and subroutines around the cursor', () => {
    const lines = [
        'main {',                       // 0
        '    &ubyte isr = $9F27',       // 1
        '    sub start() {',            // 2
        '        if x {',               // 3
        '            isr = 1',          // 4
        '        }',                    // 5
        '    }',                        // 6
        '    sub other(ubyte a) -> ubyte {',
        '        isr = 2',              // 8
        '    }',
        '}',
        'vera $4000 {',                 // 11
        '    &ubyte ctrl = $9F25 ; {',  // 12
        '}',
    ];
    assert.deepEqual(scopeAt(lines, 4, 12), ['main', 'start']);
    assert.deepEqual(scopeAt(lines, 8, 8), ['main', 'other']);
    assert.deepEqual(scopeAt(lines, 1, 4), ['main']);
    assert.deepEqual(scopeAt(lines, 12, 15), ['vera']);
    assert.deepEqual(scopeAt(lines, 13, 1), []);
});

test('a name is found in the innermost scope that has it, or as written', () => {
    const symbols = new Map([
        ['main.isr', symbol('main.isr', 'memory', 0x9f27)],
        ['cx16.VERA_CTRL', symbol('cx16.VERA_CTRL', 'memory', 0x9f25)],
    ]);
    const find = (n: string) => symbols.get(n);
    assert.equal(resolveName('isr', ['main', 'start'], find)?.address, 0x9f27);
    assert.equal(resolveName('cx16.VERA_CTRL', ['main', 'start'], find)?.address, 0x9f25);
    assert.equal(resolveName('isr', ['other'], find), undefined);
});

test('the reference shows what\'s at an address, but a banked routine by name', () => {
    assert.deepEqual(docsTarget(symbol('cx16.VERA_CTRL', 'memory', 0x9f25)), { address: 0x9f25 });
    assert.deepEqual(docsTarget(symbol('cbm.CHROUT', 'routine', 0xffd2)), { address: 0xffd2 });
    assert.deepEqual(docsTarget(symbol('cx16.audio_init', 'routine', 0xc09f, 10)), { name: 'audio_init', kind: 'kernal' });
});

test('the hover says where it is', () => {
    assert.deepEqual(hoverText({ ...symbol('cbm.CHROUT', 'routine', 0xffd2), declaration: 'extsub $FFD2 = CHROUT(ubyte character @ A)', comment: 'output a character' }),
        { code: 'extsub $FFD2 = CHROUT(ubyte character @ A)', detail: 'ROM routine at $FFD2: output a character' });
    assert.equal(hoverText(symbol('cx16.audio_init', 'routine', 0xc09f, 10)).detail, 'ROM routine at $C09F in bank 10');
    assert.equal(hoverText(symbol('cx16.r0', 'memory', 2)).detail, 'At $02');
});

test('a main file has the main block', () => {
    assert.ok(isMainProgram('%import textio\n\nmain {\n    sub start() {\n    }\n}\n'));
    assert.ok(isMainProgram('main $4000 {\n}'));
    assert.ok(!isMainProgram('helper {\n    ; main {\n}\n'));
    assert.ok(!isMainProgram('mainly {\n}'));
});
