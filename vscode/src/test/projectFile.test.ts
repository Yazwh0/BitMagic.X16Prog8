import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as path from 'path';
import { SettingDefaults, findProjectFile, get, isProg8Project, readProjectFile, resolveConfiguration } from '../projectFile';
import { buildProject } from '../launch';

const defaults: SettingDefaults = { compilerArgs: ['-srcdirs', 'lib'], optimise: true, stepIntoLibrary: true };
const workspace = path.resolve('/work');
const fromWorkspace = (p: string) => path.resolve(workspace, p);

function project(settings: object, extra: object = {}, file = path.join(workspace, 'prog8.bitmagic.json')) {
    return readProjectFile(file, JSON.stringify({ debugMode: { package: 'BitMagic.X16Prog8.Debugger', settings }, ...extra }));
}

test('a Prog8 project is named as one, or uses the Prog8 debugger', () => {
    assert.equal(isProg8Project('C:/w/prog8.bitmagic.json', {}), true);
    assert.equal(isProg8Project('C:/w/project.json', { debugMode: { package: 'BitMagic.X16Prog8.Debugger' } }), true);
    assert.equal(isProg8Project('C:/w/project.json', { debugMode: { assembly: 'C:/dev/bin/BitMagic.X16Prog8.Debugger.dll' } }), true);
    assert.equal(isProg8Project('C:/w/project.json', { debugMode: { package: 'BitMagic.X16Basic.Debugger' } }), false);
    assert.equal(isProg8Project('C:/w/project.json', { sdCardFiles: [] }), false);
});

test('the project file is found in the folder or one above, no higher than the workspace', () => {
    const file = path.join(workspace, 'prog8.bitmagic.json');
    const exists = (f: string) => f === file;

    assert.equal(findProjectFile(workspace, workspace, exists), file);
    assert.equal(findProjectFile(path.join(workspace, 'src', 'game'), workspace, exists), file);
    assert.equal(findProjectFile(path.join(workspace, 'src'), path.join(workspace, 'src'), exists), undefined);
    assert.equal(findProjectFile(path.resolve('/other'), undefined, exists), undefined);
});

test("a project's paths are from its folder, or its basePath", () => {
    const own = project({ source: 'src/main.p8' });
    assert.equal(own.folder, workspace);
    assert.equal(own.project.basePath, workspace);

    const based = project({ source: 'main.p8' }, { BasePath: 'code' });
    assert.equal(based.folder, path.join(workspace, 'code'));
    assert.equal(based.project.basePath, path.join(workspace, 'code'));
    assert.equal(based.project.BasePath, undefined, 'one basePath, whatever case it had');
    assert.equal(resolveConfiguration({}, based, defaults, fromWorkspace).program, path.join(workspace, 'code', 'main.p8'));
});

test("a BitMagic project.json is kept as it is, with no Prog8 settings", () => {
    const machine = readProjectFile(path.join(workspace, 'project.json'), '{ "basePath": "x", "memoryFillValue": 255 }');
    assert.equal(machine.settings, undefined);
    assert.equal(machine.project.basePath, 'x');

    const resolved = resolveConfiguration({ program: 'main.p8' }, machine, defaults, fromWorkspace);
    assert.deepEqual(resolved.compilerArgs, ['-srcdirs', 'lib'], 'the VSCode settings still apply');
    assert.equal(resolved.optimise, true);
});

test('project files can have comments, and keys in any case', () => {
    const p = readProjectFile(path.join(workspace, 'prog8.bitmagic.json'), `{
        // the program
        "DebugMode": { "Settings": { "Source": "main.p8", "STOPONENTRY": true, }, },
    }`);
    const resolved = resolveConfiguration({}, p, defaults, fromWorkspace);
    assert.equal(resolved.program, path.join(workspace, 'main.p8'));
    assert.equal(resolved.stopOnEntry, true);
    assert.equal(get({ Abc: 1 }, 'abc'), 1);
});

test("the project's settings are used, with absolute paths", () => {
    const p = project({
        source: 'src/main.p8', outputFolder: 'out', sourceFolder: 'elsewhere', optimise: true, compilerArgs: ['-D', 'X=1'],
        stopOnEntry: true, run: false, onProgramEnd: 'terminate', renderOnStop: false, stepIntoLibrary: true, breakpointDirectives: false,
    });
    const r = resolveConfiguration({}, p, defaults, fromWorkspace);

    assert.equal(r.program, path.join(workspace, 'src', 'main.p8'));
    assert.equal(r.outputFolder, path.join(workspace, 'out'));
    assert.equal(r.sourceFolder, path.join(workspace, 'elsewhere'));
    assert.deepEqual(r.compilerArgs, ['-D', 'X=1']);
    assert.equal(r.optimise, true);
    assert.equal(r.stopOnEntry, true);
    assert.equal(r.run, false);
    assert.equal(r.onProgramEnd, 'terminate');
    assert.equal(r.renderOnStop, false);
    assert.equal(r.stepIntoLibrary, true);
    assert.equal(r.breakpointDirectives, false);
});

test("with a project the VSCode settings don't apply: what it leaves out is the debugger's default", () => {
    const r = resolveConfiguration({}, project({ source: 'main.p8' }), defaults, fromWorkspace);

    assert.deepEqual(r.compilerArgs, []);
    assert.equal(r.optimise, false);
    assert.equal(r.stepIntoLibrary, false);
    assert.equal(r.stopOnEntry, undefined, 'left for buildProject to default');
});

test("the launch configuration wins, and its compiler arguments come after the project's", () => {
    const p = project({ source: 'main.p8', optimise: true, compilerArgs: ['-D', 'X=1'], stopOnEntry: true, outputFolder: 'out' });
    const r = resolveConfiguration({ program: 'other.p8', optimise: false, compilerArgs: ['-D', 'Y=2'], stopOnEntry: false, outputFolder: 'mine' }, p, defaults, fromWorkspace);

    assert.equal(r.program, fromWorkspace('other.p8'));
    assert.equal(r.optimise, false);
    assert.deepEqual(r.compilerArgs, ['-D', 'X=1', '-D', 'Y=2']);
    assert.equal(r.stopOnEntry, false);
    assert.equal(r.outputFolder, fromWorkspace('mine'));
});

test("without a project it's the launch configuration and the VSCode settings, as before", () => {
    const r = resolveConfiguration({ program: 'main.p8', compilerArgs: ['-x'] }, undefined, defaults, fromWorkspace);

    assert.equal(r.program, fromWorkspace('main.p8'));
    assert.deepEqual(r.compilerArgs, ['-srcdirs', 'lib', '-x']);
    assert.equal(r.optimise, true);
    assert.equal(r.stepIntoLibrary, true);
});

test("a project's program is a .prg built elsewhere, used if there's no source", () => {
    assert.equal(resolveConfiguration({}, project({ program: 'bin/game.prg' }), defaults, fromWorkspace).program, path.join(workspace, 'bin', 'game.prg'));
    assert.equal(resolveConfiguration({}, project({ source: 'main.p8', program: 'bin/game.prg' }), defaults, fromWorkspace).program, path.join(workspace, 'main.p8'));
    assert.equal(resolveConfiguration({}, project({}), defaults, fromWorkspace).program, undefined);
});

test("X16D gets the project's machine settings, an absolute basePath and the extension's own debugger", () => {
    const p = project({ source: 'main.p8', stopOnEntry: true }, { sdCardFiles: [{ source: 'data/*' }], memoryFillValue: 255 });
    const r = resolveConfiguration({}, p, defaults, fromWorkspace);
    const x16 = buildProject(r, path.join(workspace, 'build', 'main.prg'), 'C:/ext/debugmode/BitMagic.X16Prog8.Debugger.dll', {}, p.project, p.folder);

    assert.deepEqual(x16.sdCardFiles, [{ source: 'data/*' }]);
    assert.equal(x16.memoryFillValue, 255);
    assert.equal(x16.basePath, workspace);
    assert.deepEqual(Object.keys(x16.debugMode), ['assembly', 'settings'], 'no package, so X16D uses the extension\'s debugger');
    assert.equal(x16.debugMode.settings.stopOnEntry, true);
    assert.equal(x16.debugMode.settings.program, path.join(workspace, 'build', 'main.prg'));
});
