import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { projectFile, writeProject } from '../template';
import { readProjectFile, resolveConfiguration } from '../projectFile';

test('writes main.p8, its project file, a launch.json, a .gitignore and the spell checker\'s files', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-'));
    const { written, skipped } = writeProject(folder);

    assert.deepEqual(written, ['main.p8', 'prog8.bitmagic.json', path.join('.vscode', 'launch.json'), path.join('.vscode', 'extensions.json'), '.gitignore',
        'cspell.json', path.join('.vscode', 'prog8-words.txt')]);
    assert.match(fs.readFileSync(path.join(folder, '.gitignore'), 'utf8'), /^build\/$/m);
    assert.deepEqual(skipped, []);
    assert.match(fs.readFileSync(path.join(folder, 'main.p8'), 'utf8'), /sub start\(\)/);
    const launch = JSON.parse(fs.readFileSync(path.join(folder, '.vscode', 'launch.json'), 'utf8'));
    assert.equal(launch.configurations[0].type, 'prog8');
    assert.equal(launch.configurations[0].program, undefined);
    assert.equal(launch.configurations[0].project, '${workspaceFolder}/prog8.bitmagic.json');
    const extensions = JSON.parse(fs.readFileSync(path.join(folder, '.vscode', 'extensions.json'), 'utf8'));
    assert.deepEqual(extensions.recommendations, ['yazwh0.bitmagic-x16prog8', 'yazwh0.bitmagic-x16documentation']);

    // the project debugs main.p8
    const project = readProjectFile(path.join(folder, 'prog8.bitmagic.json'));
    const resolved = resolveConfiguration({}, project, { compilerArgs: [], optimise: false, stepIntoLibrary: false }, p => p);
    assert.equal(resolved.program, path.join(folder, 'main.p8'));
});

test('leaves files that are already there', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-'));
    fs.writeFileSync(path.join(folder, 'main.p8'), 'mine');

    const { written, skipped } = writeProject(folder);
    assert.deepEqual(skipped, ['main.p8']);
    assert.deepEqual(written, ['prog8.bitmagic.json', path.join('.vscode', 'launch.json'), path.join('.vscode', 'extensions.json'), '.gitignore',
        'cspell.json', path.join('.vscode', 'prog8-words.txt')]);
    assert.equal(fs.readFileSync(path.join(folder, 'main.p8'), 'utf8'), 'mine');
});

test('a project file names the Prog8 debugger and the source, with forward slashes', () => {
    assert.deepEqual(JSON.parse(projectFile(path.join('src', 'game.p8'))),
        { debugMode: { package: 'BitMagic.X16Prog8.Debugger', settings: { source: 'src/game.p8' } } });
});
