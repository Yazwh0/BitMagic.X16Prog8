// Prog8's words for a spell checker, so Code Spell Checker (cspell) doesn't flag ubyte, asmsub, kernalsafe and the
// rest. New projects get them in .vscode/prog8-words.txt, used by their cspell.json. No vscode dependency.
//
// The words are Prog8 14's, checked against the compiler: its types and keywords, directives and their values,
// %option names, encodings, @ tags, built-in functions, and the X16 library's modules and blocks. cspell splits
// words at underscores and digits (enable_floats, cx16logo), so the list is of the parts.

/** Prog8's types and keywords. */
const keywords = [
    'ubyte', 'byte', 'uword', 'word', 'long', 'float', 'bool', 'str', 'void',
    'sub', 'asmsub', 'extsub', 'romsub', 'inline', 'clobbers', 'alias', 'const', 'struct', 'enum',
    'if', 'else', 'for', 'in', 'to', 'downto', 'step', 'while', 'do', 'until', 'repeat', 'unroll', 'when',
    'return', 'break', 'continue', 'goto', 'defer', 'and', 'or', 'xor', 'not', 'as', 'true', 'false',
    'if_cs', 'if_cc', 'if_eq', 'if_z', 'if_ne', 'if_nz', 'if_pl', 'if_pos', 'if_mi', 'if_neg', 'if_vs', 'if_vc',
];

/** The % directives, and the values they take. */
const directives = [
    'address', 'align', 'asm', 'asmbinary', 'asminclude', 'breakpoint', 'encoding', 'import', 'ir', 'jmptable',
    'launcher', 'memtop', 'option', 'output', 'zeropage', 'zpallowed', 'zpreserved',
    'basicsafe', 'kernalsafe', 'floatsafe', 'dontuse', 'full', 'basic', 'none', 'prg', 'raw', 'xex', 'library',
    'enable_floats', 'no_sysinit', 'force_output', 'merge', 'no_symbol_prefixing', 'ignore_unused', 'romable', 'verafxmuls',
];

/** String encodings (iso:"text") and @ tags on variables. */
const encodingsAndTags = [
    'petscii', 'sc', 'iso', 'iso5', 'iso16', 'atascii', 'kata', 'cp437', 'c64os',
    'zp', 'requirezp', 'nozp', 'shared', 'split', 'nosplit', 'alignword', 'align64', 'alignpage', 'dirty', 'bank',
];

/** The built-in functions. */
const builtins = [
    'abs', 'bank', 'call', 'callfar', 'callfar2', 'clamp', 'divmod', 'len', 'lsb', 'lsw', 'max', 'memory', 'min',
    'mklong', 'mklong2', 'mkword', 'msb', 'msw', 'offsetof', 'peek', 'peekbool', 'peekf', 'peekl', 'peekp', 'peekw',
    'poke', 'pokebool', 'pokebowl', 'pokef', 'pokel', 'pokemon', 'pokep', 'pokew', 'pop', 'popf', 'popl', 'popp', 'popw',
    'push', 'pushf', 'pushl', 'pushp', 'pushw', 'rol', 'rol2', 'ror', 'ror2', 'rrestore', 'rsave', 'setlsb', 'setmsb',
    'sgn', 'sizeof', 'sqrt',
];

/** The X16 library's modules (%import textio) and blocks (txt.print). */
const library = [
    'adpcm', 'arena', 'bcd', 'bmx', 'buffers', 'compression', 'conv', 'coroutines', 'cx16logo', 'diskio', 'emudbg',
    'floats', 'gfx_hires', 'gfx_lores', 'graphics', 'lineclip', 'lists', 'math', 'monogfx', 'palette', 'petgfx',
    'prog8_lib', 'prog8_math', 'psg', 'serial', 'sorting', 'sprites', 'strings', 'syslib', 'test_stack', 'textio',
    'verafx', 'wavfile',
    'cbm', 'cx16', 'sys', 'txt', 'ringbuffer', 'smallringbuffer', 'smallstack', 'stack', 'prog8',
];

/** The names, as Prog8 writes them. */
export const prog8Names: readonly string[] = [...keywords, ...directives, ...encodingsAndTags, ...builtins, ...library];

/** The words cspell sees in a name: the parts between underscores and digits, of 3 letters or more. */
export function wordsOf(name: string): string[] {
    return name.split(/[_0-9]+/).filter(w => w.length >= 3);
}

export const prog8Words: readonly string[] = [...new Set(prog8Names.flatMap(wordsOf))].sort();

/** Where the word list goes in a project. */
export const wordListPath = '.vscode/prog8-words.txt';

/** The word list file: a comment, then one word a line, as cspell reads it. */
export const wordList = [
    '# Prog8\'s words, so the spell checker doesn\'t flag them. Add your own words below.',
    ...prog8Words,
].join('\n') + '\n';

/**
 * The project's cspell.json: the words as a dictionary for every file (so README and the like are covered too), and
 * the one the "add word" quick fix writes to.
 */
export const cspellJson = JSON.stringify({
    version: '0.2',
    dictionaryDefinitions: [
        { name: 'prog8', path: `./${wordListPath}`, addWords: true },
    ],
    dictionaries: ['prog8'],
}, null, 4) + '\n';
