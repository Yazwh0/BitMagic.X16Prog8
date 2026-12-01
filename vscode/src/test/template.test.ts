import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { writeProject } from '../template';

test('writes main.p8 and a launch.json', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-'));
    const { written, skipped } = writeProject(folder);

    assert.deepEqual(written, ['main.p8', path.join('.vscode', 'launch.json')]);
    assert.deepEqual(skipped, []);
    assert.match(fs.readFileSync(path.join(folder, 'main.p8'), 'utf8'), /sub start\(\)/);
    const launch = JSON.parse(fs.readFileSync(path.join(folder, '.vscode', 'launch.json'), 'utf8'));
    assert.equal(launch.configurations[0].type, 'prog8');
    assert.equal(launch.configurations[0].program, '${workspaceFolder}/main.p8');
});

test('leaves files that are already there', () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'x16prog8-'));
    fs.writeFileSync(path.join(folder, 'main.p8'), 'mine');

    const { written, skipped } = writeProject(folder);
    assert.deepEqual(skipped, ['main.p8']);
    assert.deepEqual(written, [path.join('.vscode', 'launch.json')]);
    assert.equal(fs.readFileSync(path.join(folder, 'main.p8'), 'utf8'), 'mine');
});
