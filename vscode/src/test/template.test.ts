import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { writeProject } from '../template';

test('writes main.p8, a launch.json, a .gitignore and the spell checker\'s files', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-'));
    const { written, skipped } = writeProject(folder);

    assert.deepEqual(written, ['main.p8', path.join('.vscode', 'launch.json'), path.join('.vscode', 'extensions.json'), '.gitignore',
        'cspell.json', path.join('.vscode', 'prog8-words.txt')]);
    assert.match(fs.readFileSync(path.join(folder, '.gitignore'), 'utf8'), /^build\/$/m);
    assert.deepEqual(skipped, []);
    assert.match(fs.readFileSync(path.join(folder, 'main.p8'), 'utf8'), /sub start\(\)/);
    const launch = JSON.parse(fs.readFileSync(path.join(folder, '.vscode', 'launch.json'), 'utf8'));
    assert.equal(launch.configurations[0].type, 'prog8');
    assert.equal(launch.configurations[0].program, '${workspaceFolder}/main.p8');
    const extensions = JSON.parse(fs.readFileSync(path.join(folder, '.vscode', 'extensions.json'), 'utf8'));
    assert.deepEqual(extensions.recommendations, ['yazwh0.bitmagic-x16prog8', 'yazwh0.bitmagic-x16documentation']);
});

test('leaves files that are already there', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-'));
    fs.writeFileSync(path.join(folder, 'main.p8'), 'mine');

    const { written, skipped } = writeProject(folder);
    assert.deepEqual(skipped, ['main.p8']);
    assert.deepEqual(written, [path.join('.vscode', 'launch.json'), path.join('.vscode', 'extensions.json'), '.gitignore',
        'cspell.json', path.join('.vscode', 'prog8-words.txt')]);
    assert.equal(fs.readFileSync(path.join(folder, 'main.p8'), 'utf8'), 'mine');
});
