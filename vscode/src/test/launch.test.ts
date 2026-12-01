import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as path from 'path';
import {
    bitMagicConfiguration, buildProject, compilerArguments, compilerCommand, compilerMessages, debugModeAssembly, fileFromUri,
    isSource, outputPrg, parseCompilerOutput, parseJsonWithComments, varsFile,
} from '../launch';

test('Prog8 is compiled, a .prg is not', () => {
    assert.equal(isSource('C:/work/main.p8'), true);
    assert.equal(isSource('C:/work/MAIN.P8'), true);
    assert.equal(isSource('C:/work/build/main.prg'), false);
    assert.equal(isSource('C:/work/main.c'), false);
});

test('the .prg goes in a build folder next to the source, or the output folder', () => {
    assert.equal(outputPrg('C:/work/main.p8'), path.join('C:/work', 'build', 'main.prg'));
    assert.equal(outputPrg('C:/work/main.p8', 'C:/out'), path.join('C:/out', 'main.prg'));
    assert.equal(outputPrg('C:/work/main.p8', '  '), path.join('C:/work', 'build', 'main.prg'));
});

test('a debug build: the X16, the variables dump, the listing and no optimisation', () => {
    assert.deepEqual(compilerArguments('main.p8', 'C:/out'),
        ['-target', 'cx16', '-plaintext', '-quiet', '-dumpvars', '-asmlist', '-out', 'C:/out', '-noopt', 'main.p8']);
});

test('extra arguments are kept, and optimising drops -noopt', () => {
    assert.deepEqual(compilerArguments('main.p8', 'o', ['-srcdirs', 'lib']).slice(-4), ['-noopt', '-srcdirs', 'lib', 'main.p8']);
    assert.deepEqual(compilerArguments('main.p8', 'o', [], true).slice(-2), ['o', 'main.p8']);
    assert.equal(compilerArguments('main.p8', 'o', ['-noopt']).filter(a => a === '-noopt').length, 1);
});

test('a jar runs with java, a launcher on its own', () => {
    assert.deepEqual(compilerCommand('C:/p/prog8c-12.3.5-all.jar', 'C:/java/bin/java.exe', ['-x']), { exe: 'C:/java/bin/java.exe', args: ['-jar', 'C:/p/prog8c-12.3.5-all.jar', '-x'] });
    assert.deepEqual(compilerCommand('C:/p/prog8c-12.3.5-all.jar', undefined, []), { exe: 'java', args: ['-jar', 'C:/p/prog8c-12.3.5-all.jar'] });
    assert.deepEqual(compilerCommand('/usr/bin/prog8c', undefined, ['-x']), { exe: '/usr/bin/prog8c', args: ['-x'] });
});

test('the variables dump is kept with where the compiler ran, and left out of the messages', () => {
    const stdout = 'INFO  file:///C:/w/main.p8:4:9: removing unused variable \'x\'\n---- VARIABLES DUMP ----\nZeroPage:\n  $02\tuword\tcx16.r0\n';
    assert.equal(varsFile(stdout, 'C:/w'), '# cwd: C:/w\n---- VARIABLES DUMP ----\nZeroPage:\n  $02\tuword\tcx16.r0\n');
    assert.equal(varsFile('no dump', 'C:/w'), undefined);
    assert.equal(compilerMessages(stdout, 'oops\n'), 'INFO  file:///C:/w/main.p8:4:9: removing unused variable \'x\'\noops');
});

test("Prog8's messages are read for the Problems view", () => {
    const output = [
        'INFO  file:///C:/work/main.p8:4:9: removing unused variable \'x\'',
        'ERROR file:///C:/work/main.p8:5:9: undefined symbol: unused',
        'There are 1 errors, 0 warnings, and 0 infos.',
        'WARN  file:///C:/work/lib%20dir/util.p8:12:1: shadowing',
    ].join('\r\n');

    const messages = parseCompilerOutput(output);
    assert.deepEqual(messages.map(m => [m.severity, m.line, m.column, m.message]), [
        ['info', 4, 9, 'removing unused variable \'x\''],
        ['error', 5, 9, 'undefined symbol: unused'],
        ['warning', 12, 1, 'shadowing'],
    ]);
    assert.equal(messages[1].file, path.normalize('C:/work/main.p8'));
    assert.equal(messages[2].file, path.normalize('C:/work/lib dir/util.p8'));
    assert.deepEqual(parseCompilerOutput(''), []);
});

test('file URIs become paths', () => {
    assert.equal(fileFromUri('file:///C:/a/b.p8'), path.normalize('C:/a/b.p8'));
    assert.equal(fileFromUri('file:///home/me/b.p8'), path.normalize('/home/me/b.p8'));
    assert.equal(fileFromUri('C:/plain.p8'), 'C:/plain.p8');
});

test('a program on its own gets a minimal project', () => {
    const project = buildProject({ program: 'C:/work/main.p8' }, 'C:/work/build/main.prg', 'C:/ext/debugmode/BitMagic.X16Prog8.Debugger.dll');

    assert.equal(project.startStepping, false);
    assert.equal(project.autobootRun, false);
    assert.equal(project.debugMode.assembly, 'C:/ext/debugmode/BitMagic.X16Prog8.Debugger.dll');
    assert.deepEqual(project.debugMode.settings, {
        program: path.resolve('C:/work/build/main.prg'),
        run: true,
        stopOnEntry: false,
        onProgramEnd: 'ready',
        renderOnStop: true,
        stepIntoLibrary: false,
        breakpointDirectives: true,
    });
});

test('settings and tools are passed through', () => {
    const project = buildProject(
        { program: 'a.p8', stopOnEntry: true, run: false, onProgramEnd: 'terminate', renderOnStop: false, romFile: 'rom.bin', sourceFolder: 'src', stepIntoLibrary: true, breakpointDirectives: false },
        'a.prg', 'mode.dll', { libraryFolder: 'C:/lib', tass64: 'C:/t/64tass.exe' });

    const s = project.debugMode.settings;
    assert.equal(project.romFile, 'rom.bin');
    assert.equal(s.stopOnEntry, true);
    assert.equal(s.run, false);
    assert.equal(s.onProgramEnd, 'terminate');
    assert.equal(s.renderOnStop, false);
    assert.equal(s.sourceFolder, path.resolve('src'));
    assert.equal(s.stepIntoLibrary, true);
    assert.equal(s.breakpointDirectives, false);
    assert.equal(s.libraryFolder, 'C:/lib');
    assert.equal(s.tass64, 'C:/t/64tass.exe');
});

test("a user's project is kept, with the debug mode added", () => {
    const base = { sdCardFiles: [{ source: 'x.prg' }], startStepping: true, debugMode: { assembly: 'old.dll' } };
    const project = buildProject({ program: 'a.p8' }, 'a.prg', 'mode.dll', {}, base, 'C:/work');

    assert.deepEqual(project.sdCardFiles, [{ source: 'x.prg' }]);
    assert.equal(project.startStepping, false);
    assert.equal(project.basePath, 'C:/work');
    assert.equal(project.debugMode.assembly, 'mode.dll');
    assert.equal(base.debugMode.assembly, 'old.dll', 'the original is not changed');
});

test('the BitMagic configuration runs the project, marked as ours', () => {
    const config = bitMagicConfiguration('Debug', 'C:/s/p.json', 'C:/work');
    assert.equal(config.type, 'bmasm');
    assert.equal(config.program, 'C:/s/p.json');
    assert.equal(config.cwd, 'C:/work');
    assert.equal(config.x16prog8, true);
});

test('project files can have comments and trailing commas', () => {
    const parsed = parseJsonWithComments(`{
        // a comment
        "source": "http://example/x", /* block */
        "list": [1, 2,],
        "text": "a // not a comment",
    }`);
    assert.deepEqual(parsed, { source: 'http://example/x', list: [1, 2], text: 'a // not a comment' });
});

test('the debug mode comes from the setting or the extension', () => {
    assert.equal(debugModeAssembly('', 'C:/ext'), path.join('C:/ext', 'debugmode', 'BitMagic.X16Prog8.Debugger.dll'));
    assert.equal(debugModeAssembly('C:/dev/bin', 'C:/ext'), path.join('C:/dev/bin', 'BitMagic.X16Prog8.Debugger.dll'));
    assert.equal(debugModeAssembly('C:/dev/my.dll', 'C:/ext'), 'C:/dev/my.dll');
});
