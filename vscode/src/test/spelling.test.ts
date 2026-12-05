import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { cspellJson, prog8Names, prog8Words, wordList, wordListPath, wordsOf } from '../spelling';
import { writeProject } from '../template';

// the keywords and types the syntax colouring knows, read from the grammar, so one added there can't be missed here
function grammarWords(): string[] {
    const grammar = fs.readFileSync(path.join(__dirname, '..', '..', 'syntaxes', 'prog8.tmLanguage.json'), 'utf8');
    const words: string[] = [];
    for (const m of grammar.matchAll(/\\\\b\((?:\?:)?([a-z_|]+)\)\\\\b/g))
        words.push(...m[1].split('|'));
    return words;
}

test('every keyword and type the grammar colours is a word', () => {
    const fromGrammar = grammarWords();
    assert.ok(fromGrammar.includes('ubyte') && fromGrammar.includes('downto'), `the grammar's words weren't found: ${fromGrammar}`);
    const words = new Set(prog8Words);
    const missing = fromGrammar.flatMap(wordsOf).filter(w => !words.has(w));
    assert.deepEqual(missing, []);
});

test('the words the spell checker would flag are there', () => {
    for (const w of ['ubyte', 'uword', 'asmsub', 'extsub', 'romsub', 'downto', 'kernalsafe', 'basicsafe', 'zeropage', 'petscii',
        'nosplit', 'mkword', 'pokemon', 'rrestore', 'textio', 'diskio', 'sysinit', 'prog'])
        assert.ok(prog8Words.includes(w), w);
});

test('names are split as cspell splits them', () => {
    assert.deepEqual(wordsOf('enable_floats'), ['enable', 'floats']);
    assert.deepEqual(wordsOf('cx16logo'), ['logo']);
    assert.deepEqual(wordsOf('if'), []);
    assert.ok(prog8Names.includes('no_sysinit'));
});

test('the words are what cspell can match: letters, sorted, no repeats', () => {
    for (const w of prog8Words)
        assert.match(w, /^[a-z]{3,}$/, w);
    assert.deepEqual([...prog8Words], [...new Set(prog8Words)].sort());
});

test('a new project gets the cspell files, and cspell.json uses the word list', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-spelling-'));
    writeProject(folder);

    const config = JSON.parse(fs.readFileSync(path.join(folder, 'cspell.json'), 'utf8'));
    assert.deepEqual(config, JSON.parse(cspellJson));
    assert.deepEqual(config.dictionaries, ['prog8']);
    assert.equal(path.normalize(path.join(folder, config.dictionaryDefinitions[0].path)), path.normalize(path.join(folder, wordListPath)));

    const text = fs.readFileSync(path.join(folder, wordListPath), 'utf8');
    assert.equal(text, wordList);
    assert.deepEqual(text.split('\n').filter(l => l && !l.startsWith('#')), [...prog8Words]);
});
