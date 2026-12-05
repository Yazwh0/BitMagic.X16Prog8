import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import { AsmSymbol } from '../asmSymbols';
import { docsTarget, helpAt, hoverText, isMainProgram, nameAt, resolveName, scopeAt, tidyDeclaration } from '../docLink';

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

test('a subroutine isn\'t in the X16 Reference', () => {
    assert.equal(docsTarget({ name: 'txt.print', kind: 'subroutine', declaration: '' }), undefined);
});

test('the hover says where it is, with the declaration\'s comment when there\'s no other help', () => {
    assert.deepEqual(hoverText({ ...symbol('cbm.CHROUT', 'routine', 0xffd2), declaration: 'extsub $FFD2 = CHROUT(ubyte character @ A)', comment: 'output a character' }),
        { code: 'extsub $FFD2 = CHROUT(ubyte character @ A)', detail: 'ROM routine at $FFD2', help: ['output a character'] });
    assert.equal(hoverText(symbol('cx16.audio_init', 'routine', 0xc09f, 10)).detail, 'ROM routine at $C09F in bank 10');
    assert.equal(hoverText(symbol('cx16.r0', 'memory', 2)).detail, 'At $02');
});

test('a subroutine\'s hover is its tidied declaration and its help', () => {
    const print = { name: 'txt.print', kind: 'subroutine' as const, declaration: 'asmsub  print (str text @ AY) clobbers(A,Y)  {' };
    assert.deepEqual(hoverText(print, ['print a string']), { code: 'asmsub print(str text @ AY) clobbers(A,Y)', detail: undefined, help: ['print a string'] });
    assert.deepEqual(hoverText(print).help, []);
});

test('declarations are tidied for the hover', () => {
    assert.equal(tidyDeclaration('sub  square (ubyte n) -> uword {'), 'sub square(ubyte n) -> uword');
    assert.equal(tidyDeclaration('&ubyte  VERA_CTRL           = VERA_BASE + $0005'), '&ubyte VERA_CTRL = VERA_BASE + $0005');
});

// as the library has them (shared_cbm_textio_functions.p8 and syslib.p8), and as you might write your own
const source = [
    '    asmsub  print (str text @ AY) clobbers(A,Y)  {',                                  // 1
    '    \t; ---- print zero terminated string, in PETSCII encoding, from A/Y',            // 2
    '    \t; note: the compiler contains an optimization that will replace',              // 3
    '    \t;       a call to this subroutine with a string argument of just one char,',   // 4
    '    \t%asm {{',                                                                       // 5
    '',                                                                                    // 6
    'extsub $FFD2 = CHROUT(ubyte character @ A)    ; (via 806 ($326)) output a character', // 7
    '',                                                                                    // 8
    '    ; Draws the board.',                                                              // 9
    '    ; Call it after clearing the screen.',                                            // 10
    '    sub draw_board() {',                                                              // 11
    '        txt.clear_screen()',                                                          // 12
    '    asmsub  plot  (ubyte col @ Y, ubyte row @ X) {',                                  // 13
    '\t%asm  {{',                                                                          // 14
].map(l => l.replace(/\t/g, '    '));

test('help from the comments that start a subroutine\'s body, without the ----', () => {
    assert.deepEqual(helpAt(source, 1), [
        'print zero terminated string, in PETSCII encoding, from A/Y',
        'note: the compiler contains an optimization that will replace',
        '      a call to this subroutine with a string argument of just one char,',
    ]);
});

test('help from the comment on the declaration\'s line', () => {
    assert.deepEqual(helpAt(source, 7), ['(via 806 ($326)) output a character']);
});

test('help from the comments above, when the body doesn\'t start with any', () => {
    assert.deepEqual(helpAt(source, 11), ['Draws the board.', 'Call it after clearing the screen.']);
});

test('no help when there are no comments', () => {
    assert.deepEqual(helpAt(source, 13), []);
    assert.deepEqual(helpAt(source, 99), []);
});

test('a main file has the main block', () => {
    assert.ok(isMainProgram('%import textio\n\nmain {\n    sub start() {\n    }\n}\n'));
    assert.ok(isMainProgram('main $4000 {\n}'));
    assert.ok(!isMainProgram('helper {\n    ; main {\n}\n'));
    assert.ok(!isMainProgram('mainly {\n}'));
});

test('a constant\'s hover gives its value, and a parameter\'s its subroutine', () => {
    assert.equal(hoverText({ name: 'txt.DEFAULT_WIDTH', kind: 'constant', value: 80, declaration: 'const ubyte DEFAULT_WIDTH = 80' }).detail, '= 80 ($50)');
    assert.equal(hoverText({ name: 'main.BASE', kind: 'constant', value: 0x9f20, declaration: '' }).detail, '= 40736 ($9F20)');
    assert.equal(hoverText({ name: 'main.square.n', kind: 'variable', parameterOf: 'main.square', declaration: 'ubyte n' }).detail, 'A parameter of main.square');
    assert.equal(hoverText({ name: 'sys.MIN_BYTE', kind: 'constant', value: -128, declaration: '' }).detail, '= -128');
    assert.equal(hoverText({ name: 'floats.PI', kind: 'constant', value: Math.PI, declaration: 'const float PI = π' }).detail, '= 3.141592653589793');
    assert.equal(hoverText({ name: 'main.TWO', kind: 'constant', value: 2, declaration: 'const float TWO = 2.0' }).detail, '= 2');
    assert.equal(hoverText({ name: 'main.total', kind: 'variable', declaration: 'uword total' }).detail, undefined);
});
