import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as path from 'path';
import { Platform, ToolSettings, checkTools, jarVersion, jarVersionText, parseJavaVersion, parseReleases, resolveVersion } from '../tools';

/** A machine with just these files, and these Java versions. */
function fakeMachine(files: string[], javaVersions: Record<string, string> = {}, env: Record<string, string> = {}): Platform {
    const all = new Set(files.map(f => path.normalize(f)));
    const folders = new Set<string>();
    for (const f of all)
        for (let d = path.dirname(f); d !== path.dirname(d); d = path.dirname(d))
            folders.add(d);
    return {
        env: { PATH: '', ...env },
        isWindows: true,
        exists: f => all.has(path.normalize(f)) || folders.has(path.normalize(f)),
        isDirectory: f => folders.has(path.normalize(f)),
        readDirectory: f => [...new Set([...all, ...folders].filter(x => path.dirname(x) === path.normalize(f)).map(x => path.basename(x)))],
        javaVersionText: async java => javaVersions[path.normalize(java)],
    };
}

const noSettings: ToolSettings = { compilerPath: '', javaPath: '', tass64Path: '', downloadedJar: 'C:/ext/prog8/12.3.5/prog8c-12.3.5-all.jar' };
const java21 = 'openjdk version "21.0.13" 2026-11-17 LTS';
const java8 = 'java version "1.8.0_391"';

test('Java versions are read from java -version', () => {
    assert.equal(parseJavaVersion(java21), 21);
    assert.equal(parseJavaVersion(java8), 8);
    assert.equal(parseJavaVersion('openjdk version "17" 2021-09-14'), 17);
    assert.equal(parseJavaVersion('nonsense'), undefined);
});

test('compiler versions come from the jar name', () => {
    assert.deepEqual(jarVersion('C:/x/prog8c-12.3.5-all.jar'), [12, 3, 5]);
    assert.deepEqual(jarVersion('prog8compiler-10.2.1-all.jar'), [10, 2, 1]);
    assert.equal(jarVersion('prog8c.cmd'), undefined);
});

test('everything found: no problems', async () => {
    const machine = fakeMachine(
        ['C:/jdk/bin/java.exe', 'C:/tools/64tass.exe', 'C:/Users/me/AppData/Local/BitMagic/Prog8/12.3.5/prog8c-12.3.5-all.jar'],
        { [path.normalize('C:/jdk/bin/java.exe')]: java21 },
        { PATH: 'C:/jdk/bin;C:/tools', LOCALAPPDATA: 'C:/Users/me/AppData/Local' });

    const check = await checkTools(noSettings, machine);
    assert.deepEqual(check.problems, []);
    assert.equal(check.javaVersion, 21);
    assert.equal(path.normalize(check.tass64!), path.normalize('C:/tools/64tass.exe'));
    assert.equal(path.basename(check.prog8c!), 'prog8c-12.3.5-all.jar');
});

test('each missing tool is a problem, and nothing is guessed', async () => {
    const check = await checkTools(noSettings, fakeMachine([]));
    assert.deepEqual(check.problems.map(p => p.tool), ['prog8c', 'java', 'tass64']);
    assert.ok(check.problems.every(p => !p.warning));
});

test('64tass missing on its own says so', async () => {
    const machine = fakeMachine(['C:/jdk/bin/java.exe', 'C:/p8/prog8c-12.3.5-all.jar'], { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/jdk/bin;C:/p8' });
    const check = await checkTools(noSettings, machine);
    assert.deepEqual(check.problems.map(p => p.tool), ['tass64']);
    assert.match(check.problems[0].message, /64tass/);
});

test('a Java that is too old is passed over for a newer one, or reported', async () => {
    const files = ['C:/old/bin/java.exe', 'C:/Program Files/Eclipse Adoptium/jdk-21/bin/java.exe', 'C:/t/64tass.exe', 'C:/p8/prog8c-12.3.5-all.jar'];
    const versions = { [path.normalize('C:/old/bin/java.exe')]: java8, [path.normalize('C:/Program Files/Eclipse Adoptium/jdk-21/bin/java.exe')]: java21 };
    const env = { PATH: 'C:/old/bin;C:/t;C:/p8', ProgramFiles: 'C:/Program Files' };

    const check = await checkTools(noSettings, fakeMachine(files, versions, env));
    assert.deepEqual(check.problems, []);
    assert.equal(check.javaVersion, 21);

    const onlyOld = await checkTools(noSettings, fakeMachine(files.filter(f => !f.includes('jdk-21')), versions, env));
    assert.deepEqual(onlyOld.problems.map(p => p.tool), ['java']);
    assert.match(onlyOld.problems[0].message, /Java 8/);
});

test('JDKs in other vendors\' folders are found', async () => {
    const java = 'C:/Program Files/Amazon Corretto/jdk21.0.5_11/bin/java.exe';
    const check = await checkTools(noSettings, fakeMachine([java, 'C:/t/64tass.exe', 'C:/p8/prog8c-12.3.5-all.jar'],
        { [path.normalize(java)]: java21 }, { PATH: 'C:/t;C:/p8', ProgramFiles: 'C:/Program Files' }));
    assert.deepEqual(check.problems, []);
    assert.equal(path.normalize(check.java!), path.normalize(java));
});

test('a compiler jar in a PATH folder is found, the newest first', async () => {
    const machine = fakeMachine(['C:/p8/prog8c-12.3.5-all.jar', 'C:/p8/prog8c-12.2.0-all.jar', 'C:/jdk/bin/java.exe', 'C:/t/64tass.exe'],
        { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/p8;C:/jdk/bin;C:/t' });
    const check = await checkTools(noSettings, machine);
    assert.equal(path.basename(check.prog8c!), 'prog8c-12.3.5-all.jar');
});

test('an old compiler is a warning, not a stop', async () => {
    const machine = fakeMachine(['C:/p8/prog8compiler-10.2.1-all.jar', 'C:/jdk/bin/java.exe', 'C:/t/64tass.exe'],
        { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/p8;C:/jdk/bin;C:/t' });
    const check = await checkTools(noSettings, machine);
    assert.equal(check.problems.length, 1);
    assert.equal(check.problems[0].warning, true);
    assert.match(check.problems[0].message, /10\.2\.1/);
});

test('a launcher needs no Java of ours', async () => {
    const check = await checkTools(noSettings, fakeMachine(['C:/p8/prog8c.cmd', 'C:/t/64tass.exe'], {}, { PATH: 'C:/p8;C:/t' }));
    assert.deepEqual(check.problems, []);
    assert.equal(check.java, undefined);
});

test('settings that point nowhere are reported, not looked past', async () => {
    const machine = fakeMachine(['C:/jdk/bin/java.exe', 'C:/t/64tass.exe', 'C:/p8/prog8c-12.3.5-all.jar'],
        { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/jdk/bin;C:/t;C:/p8' });
    const check = await checkTools({ ...noSettings, tass64Path: 'C:/nowhere/64tass.exe', javaPath: 'C:/nojdk' }, machine);
    assert.deepEqual(check.problems.map(p => p.tool), ['java', 'tass64']);
    assert.match(check.problems[1].message, /bitMagicX16Prog8\.tass64Path/);
});

// ---- choosing a Prog8 version

const githubReleases = [
    { tag_name: 'v12.3.5', prerelease: false, published_at: '2026-10-29T19:19:26Z', assets: [{ name: 'prog8c-12.3.5-all.jar', browser_download_url: 'https://x/12.3.5.jar' }] },
    { tag_name: 'v14.0-BETA4', prerelease: true, published_at: '2026-11-22T19:53:12Z', assets: [{ name: 'prog8c-14.0-BETA4-all.jar', browser_download_url: 'https://x/beta4.jar' }, { name: 'source.zip' }] },
    { tag_name: 'v12.3.4', prerelease: false, published_at: '2026-09-12T10:00:00Z', assets: [{ name: 'prog8c-12.3.4-all.jar', browser_download_url: 'https://x/12.3.4.jar' }] },
    { tag_name: 'v1.0-docs', prerelease: false, published_at: '2026-12-01T00:00:00Z', assets: [] },
    { tag_name: 'v15.0', draft: true, prerelease: false, published_at: '2026-12-01T00:00:00Z', assets: [{ name: 'prog8c-15.0-all.jar', browser_download_url: 'https://x/15.jar' }] },
];

test('releases with a compiler jar are listed newest first, drafts and jar-less ones left out', () => {
    const releases = parseReleases(githubReleases);
    assert.deepEqual(releases.map(r => [r.version, r.prerelease, r.jarName]), [
        ['14.0-BETA4', true, 'prog8c-14.0-BETA4-all.jar'],
        ['12.3.5', false, 'prog8c-12.3.5-all.jar'],
        ['12.3.4', false, 'prog8c-12.3.4-all.jar'],
    ]);
    assert.equal(releases[0].jarUrl, 'https://x/beta4.jar');
});

test('the version setting: empty is the tested one, latest skips betas, latest-beta does not', () => {
    const releases = parseReleases(githubReleases);
    assert.equal(resolveVersion('', releases), undefined);
    assert.equal(resolveVersion('latest', releases), '12.3.5');
    assert.equal(resolveVersion('LATEST-BETA', releases), '14.0-BETA4');
    assert.equal(resolveVersion('v12.3.4', releases), '12.3.4');
    assert.equal(resolveVersion('latest', []), undefined);
});

test('beta versions come from the jar name', () => {
    assert.equal(jarVersionText('C:/x/prog8c-14.0-BETA4-all.jar'), '14.0-BETA4');
    assert.equal(jarVersionText('prog8c-12.3.5-all.jar'), '12.3.5');
    assert.equal(jarVersionText('prog8c.cmd'), undefined);
});

test('a chosen version is the extension\'s download of it, with a note that it isn\'t the tested one', async () => {
    const files = ['C:/ext/prog8/14.0-BETA4/prog8c-14.0-BETA4-all.jar', 'C:/jdk/bin/java.exe', 'C:/t/64tass.exe', 'C:/p8/prog8c-12.3.5-all.jar'];
    const machine = fakeMachine(files, { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/jdk/bin;C:/t;C:/p8' });
    const check = await checkTools({ ...noSettings, version: '14.0-BETA4', versionFolder: 'C:/ext/prog8/14.0-BETA4' }, machine);

    assert.equal(path.basename(check.prog8c!), 'prog8c-14.0-BETA4-all.jar');
    assert.equal(check.problems.length, 1);
    assert.equal(check.problems[0].info, true);
    assert.match(check.problems[0].message, /14\.0-BETA4.*12\.3\.5/);
});

test('a chosen version not downloaded yet can be fetched, and nothing else is used instead', async () => {
    const machine = fakeMachine(['C:/jdk/bin/java.exe', 'C:/t/64tass.exe', 'C:/p8/prog8c-12.3.5-all.jar'],
        { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/jdk/bin;C:/t;C:/p8' });
    const check = await checkTools({ ...noSettings, version: '12.3.4', versionFolder: 'C:/ext/prog8/12.3.4' }, machine);

    assert.equal(check.prog8c, undefined);
    assert.equal(check.problems.length, 1);
    assert.equal(check.problems[0].downloadable, true);
});

test('the tested version gets no note', async () => {
    const machine = fakeMachine(['C:/jdk/bin/java.exe', 'C:/t/64tass.exe', 'C:/p8/prog8c-12.3.5-all.jar'],
        { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/jdk/bin;C:/t;C:/p8' });
    assert.deepEqual((await checkTools(noSettings, machine)).problems, []);
});

test('supported versions: 12.3.1 and later, 14 betas included', async () => {
    const { isSupported, supportedReleases } = await import('../tools');
    for (const v of ['12.3.1', '12.3.5', '14.0-BETA1', '14.0-BETA4', '14.0', '15.1'])
        assert.equal(isSupported(v), true, v);
    for (const v of ['12.3', '12.2.1', '12.0', '11.4.1', 'nonsense'])
        assert.equal(isSupported(v), false, v);

    const releases = parseReleases([
        ...githubReleases,
        { tag_name: 'v12.2.1', prerelease: false, published_at: '2026-06-20T00:00:00Z', assets: [{ name: 'prog8c-12.2.1-all.jar', browser_download_url: 'https://x/12.2.1.jar' }] },
        { tag_name: 'v12.3', prerelease: false, published_at: '2026-08-05T00:00:00Z', assets: [{ name: 'prog8c-12.3-all.jar', browser_download_url: 'https://x/12.3.jar' }] },
    ]);
    assert.deepEqual(supportedReleases(releases).map(r => r.version), ['14.0-BETA4', '12.3.5', '12.3.4']);
});

test("a beta is left out once its release is out, but a later version's isn't", async () => {
    const { supportedReleases } = await import('../tools');
    const release = (version: string, prerelease: boolean, published: string) =>
        ({ tag_name: `v${version}`, prerelease, published_at: `${published}T00:00:00Z`, assets: [{ name: `prog8c-${version}-all.jar`, browser_download_url: `https://x/${version}.jar` }] });

    const releases = parseReleases([
        release('14.1-BETA1', true, '2027-01-10'),
        release('14.0', false, '2026-12-05'),
        release('14.0-BETA4', true, '2026-11-22'),
        release('12.3.5', false, '2026-10-29'),
        release('14.0-BETA1', true, '2026-09-01'),
    ]);
    assert.deepEqual(supportedReleases(releases).map(r => r.version), ['14.1-BETA1', '14.0', '12.3.5']);
});

test('an unsupported version chosen by hand is a warning, not a stop', async () => {
    const files = ['C:/ext/prog8/12.2.1/prog8c-12.2.1-all.jar', 'C:/jdk/bin/java.exe', 'C:/t/64tass.exe'];
    const machine = fakeMachine(files, { [path.normalize('C:/jdk/bin/java.exe')]: java21 }, { PATH: 'C:/jdk/bin;C:/t' });
    const check = await checkTools({ ...noSettings, version: '12.2.1', versionFolder: 'C:/ext/prog8/12.2.1' }, machine);
    assert.equal(check.problems.length, 1);
    assert.equal(check.problems[0].warning, true);
    assert.match(check.problems[0].message, /12\.2\.1.*doesn't support/);
});
