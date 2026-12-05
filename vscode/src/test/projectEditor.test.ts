// The settings page's editing, against the real prog8Project.schema.json, so a generator change that would break
// the page shows up here. BitMagic's own tests for this code (projectEditor.logic.test.ts) cover its schema.
import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as path from 'path';
import { addItem, minimalChange, moveItem, parseProject, removeItem, setValue } from '../projectEditor/projectEditor.logic';
import { Schema, displayName, parseNumber, schemaAt } from '../projectEditor/projectEditor.schema';

const schema: Schema = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'prog8Project.schema.json'), 'utf8'));
const value = (text: string) => parseProject(text).value;
const minimal = '{\n    "debugMode": {\n        "package": "BitMagic.X16Prog8.Debugger",\n        "settings": {\n            "source": "main.p8"\n        }\n    }\n}';

test("the schema's Prog8 settings are shown at the top of the page, in their own categories", () => {
    assert.equal(schema.properties!.debugMode['x-flatten'], true);
    assert.equal(schema.properties!.debugMode.properties!.settings['x-flatten'], true);
    assert.equal(schemaAt(schema, {}, ['debugMode', 'settings', 'source'])?.['x-category'], 'Build');
    assert.deepEqual(schema['x-categoryOrder']!.slice(0, 2), ['Build', 'Debugging']);
});

test('a Prog8 setting is added to debugMode.settings, and taken out when set back to the default', () => {
    const on = setValue(minimal, schema, ['debugMode', 'settings', 'stopOnEntry'], true);
    assert.deepEqual(value(on), { debugMode: { package: 'BitMagic.X16Prog8.Debugger', settings: { source: 'main.p8', stopOnEntry: true } } });
    assert.equal(setValue(on, schema, ['debugMode', 'settings', 'stopOnEntry'], false), minimal);
});

test('a default that is true is written when it is turned off', () => {
    assert.deepEqual((value(setValue(minimal, schema, ['debugMode', 'settings', 'run'], false)) as any).debugMode.settings.run, false);
});

test('settings are created in a file without them, and empty sections are taken out', () => {
    const text = setValue('{}', schema, ['debugMode', 'settings', 'optimise'], true);
    assert.deepEqual(value(text), { debugMode: { settings: { optimise: true } } });
    assert.deepEqual(value(setValue(text, schema, ['debugMode', 'settings', 'optimise'], false)), {});
});

test('the source has no default, so it is always written', () => {
    assert.deepEqual((value(setValue('{}', schema, ['debugMode', 'settings', 'source'], 'game.p8')) as any).debugMode.settings.source, 'game.p8');
});

test('BitMagic settings are edited as usual', () => {
    assert.deepEqual((value(setValue(minimal, schema, ['memoryFillValue'], 255)) as any).memoryFillValue, 255);
    assert.equal(setValue(setValue(minimal, schema, ['memoryFillValue'], 255), schema, ['memoryFillValue'], 0), minimal);
});

test('comments, keys spelt differently and settings the schema does not know are kept', () => {
    const text = '{\n    // the program\n    "DebugMode": { "Settings": { "Source": "main.p8" } },\n    "somethingNew": 1\n}';
    const result = setValue(text, schema, ['debugMode', 'settings', 'source'], 'game.p8');
    assert.match(result, /\/\/ the program/);
    assert.deepEqual(value(result), { DebugMode: { Settings: { Source: 'game.p8' } }, somethingNew: 1 });
});

test('lists: SD card files are added, moved and removed', () => {
    let text = addItem(minimal, ['sdCardFiles'], { source: 'a.bin' });
    text = addItem(text, ['sdCardFiles'], { source: 'b.bin' });
    assert.deepEqual((value(moveItem(text, ['sdCardFiles'], 1, -1)) as any).sdCardFiles, [{ source: 'b.bin' }, { source: 'a.bin' }]);
    assert.deepEqual((value(removeItem(text, schema, ['sdCardFiles'], 0)) as any).sdCardFiles, [{ source: 'b.bin' }]);
    assert.equal(removeItem(removeItem(text, schema, ['sdCardFiles'], 0), schema, ['sdCardFiles'], 0), minimal);
});

test('compiler arguments are a list of strings, empty by default', () => {
    const text = setValue(minimal, schema, ['debugMode', 'settings', 'compilerArgs'], ['-D', 'X=1']);
    assert.deepEqual((value(text) as any).debugMode.settings.compilerArgs, ['-D', 'X=1']);
    assert.equal(setValue(text, schema, ['debugMode', 'settings', 'compilerArgs'], []), minimal);
});

test("a file that doesn't parse says where", () => {
    assert.match(parseProject('{\n  "a": \n}').error!, /line 3/);
    assert.equal(parseProject('[]').error, 'The file should hold a JSON object.');
});

test('helpers: names, numbers and the smallest change', () => {
    assert.equal(displayName('sdCardFinalOutput'), 'SD Card Final Output');
    assert.equal(displayName('stepIntoLibrary'), 'Step Into Library');
    assert.equal(parseNumber('$c000', true), 0xc000);
    assert.equal(parseNumber('1.5', true), undefined);
    assert.deepEqual(minimalChange('{ "a": 1 }', '{ "a": 22 }'), { offset: 7, length: 1, text: '22' });
    assert.equal(minimalChange('abc', 'abc'), undefined);
});
