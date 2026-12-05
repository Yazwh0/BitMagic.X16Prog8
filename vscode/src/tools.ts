// Finds the tools a Prog8 build needs (the compiler, Java and 64tass) and says what's wrong when they aren't
// there or won't do. No vscode dependency, so it can be tested on its own; compiler.ts shows the results.
import * as cp from 'child_process';
import * as fs from 'fs';
import * as path from 'path';

/** The Prog8 release the extension downloads when there isn't one (and that the debugger is tested with). */
export const prog8Version = '12.3.5';
export const jarName = `prog8c-${prog8Version}-all.jar`;
/** Prog8 needs Java 17 or later. */
export const minimumJava = 17;
/**
 * The oldest Prog8 the debugger supports: 12.3.x and 14 are. Older ones write the files it reads
 * differently, or (12.3.0 on Windows) fail on the library's own paths.
 */
export const minimumSupported = [12, 3, 1];
export const supportedText = '12.3.1 and later, including 14.0';

/** The numbers at the start of a version: 14.0-BETA4 is [14, 0], 12.3 is [12, 3]. */
export function versionNumbers(version: string): number[] {
    const m = version.replace(/^v/i, '').match(/^\d+(?:\.\d+)*/);
    return m ? m[0].split('.').map(Number) : [];
}

/** Whether the debugger supports a Prog8 version. */
export function isSupported(version: string): boolean {
    const numbers = versionNumbers(version);
    return numbers.length > 0 && compareVersions(numbers, minimumSupported) >= 0;
}

export interface ToolSettings {
    compilerPath: string;
    javaPath: string;
    tass64Path: string;
    /** Where the extension keeps a Prog8 it downloaded. */
    downloadedJar: string;
    /** A Prog8 version chosen with bitMagicX16Prog8.prog8Version (latest and latest-beta already worked out), if any. */
    version?: string;
    /** Where the extension keeps that version's jar. */
    versionFolder?: string;
}

export type ToolName = 'prog8c' | 'java' | 'tass64';

/** Something that stops a build (or, as a warning, may cause trouble). */
export interface ToolProblem {
    tool: ToolName;
    message: string;
    /** Only a warning: a build can still be tried. */
    warning?: boolean;
    /** Only worth knowing: written to the output, not shown as a message. */
    info?: boolean;
    /** The chosen Prog8 version isn't downloaded yet; the extension can fetch it. */
    downloadable?: boolean;
}

export interface ToolCheck {
    prog8c?: string;
    java?: string;
    javaVersion?: number;
    tass64?: string;
    problems: ToolProblem[];
}

export interface Platform {
    env: NodeJS.ProcessEnv;
    isWindows: boolean;
    exists(file: string): boolean;
    isDirectory(file: string): boolean;
    readDirectory(folder: string): string[];
    /** The output of `java -version` (it writes to stderr), or undefined if it couldn't be run. */
    javaVersionText(java: string): Promise<string | undefined>;
}

/** The real machine. */
export const machine: Platform = {
    env: process.env,
    isWindows: process.platform === 'win32',
    exists: f => fs.existsSync(f),
    isDirectory: f => { try { return fs.statSync(f).isDirectory(); } catch { return false; } },
    readDirectory: f => { try { return fs.readdirSync(f); } catch { return []; } },
    javaVersionText: java => new Promise(resolve => {
        cp.execFile(java, ['-version'], { windowsHide: true, timeout: 15000 }, (error, stdout, stderr) => {
            const text = `${stderr ?? ''}${stdout ?? ''}`;
            resolve(error && !text ? undefined : text);
        });
    }),
};

/** The major version from `java -version`: <c>openjdk version "21.0.13"</c> is 21, <c>java version "1.8.0_391"</c> is 8. */
export function parseJavaVersion(text: string): number | undefined {
    const m = text.match(/version "(\d+)(?:\.(\d+))?/);
    if (!m)
        return undefined;
    const major = Number(m[1]);
    return major === 1 && m[2] ? Number(m[2]) : major;
}

/** The version in a compiler jar's name, eg 12.3.5 from prog8c-12.3.5-all.jar (or prog8compiler-10.2.1-all.jar). */
export function jarVersion(file: string): number[] | undefined {
    const m = path.basename(file).match(/^prog8(?:c|compiler)-(\d+(?:\.\d+)*)/i);
    return m ? m[1].split('.').map(Number) : undefined;
}

/** The whole version in a compiler jar's name, betas included: 14.0-BETA4 from prog8c-14.0-BETA4-all.jar. */
export function jarVersionText(file: string): string | undefined {
    const m = path.basename(file).match(/^prog8(?:c|compiler)-(.+?)(?:-all)?\.jar$/i);
    return m ? m[1] : undefined;
}

export interface Release {
    /** As Prog8 names it, without the v: 12.3.5, 14.0-BETA4. */
    version: string;
    prerelease: boolean;
    published: string;
    jarName: string;
    jarUrl: string;
}

/** Prog8's GitHub releases (the API's JSON) that have a compiler jar, newest first. */
export function parseReleases(json: any[]): Release[] {
    const releases: Release[] = [];
    for (const r of json ?? []) {
        if (r.draft)
            continue;
        const jar = (r.assets ?? []).find((a: any) => /^prog8(c|compiler).*\.jar$/i.test(a.name ?? ''));
        if (!jar || typeof r.tag_name !== 'string')
            continue;
        releases.push({
            version: r.tag_name.replace(/^v/i, ''),
            prerelease: !!r.prerelease,
            published: r.published_at ?? '',
            jarName: jar.name,
            jarUrl: jar.browser_download_url,
        });
    }
    return releases.sort((a, b) => b.published.localeCompare(a.published));
}

/**
 * The releases the debugger supports, for the version picker. A beta is left out once its release is out (14.0's
 * betas once there's a 14.0), as the release replaces it.
 */
export function supportedReleases(releases: Release[]): Release[] {
    const supported = releases.filter(r => isSupported(r.version));
    const stable = supported.filter(r => !r.prerelease).map(r => versionNumbers(r.version));
    return supported.filter(r => !r.prerelease || !stable.some(s => compareVersions(s, versionNumbers(r.version)) >= 0));
}

/**
 * The version a prog8Version setting means: empty for the tested version (handled as no choice), latest for the
 * newest stable release, latest-beta for the newest of all, or the version itself.
 */
export function resolveVersion(setting: string, releases: Release[]): string | undefined {
    const s = setting.trim().replace(/^v/i, '');
    if (!s)
        return undefined;
    if (s.toLowerCase() === 'latest')
        return supportedReleases(releases).find(r => !r.prerelease)?.version;
    if (s.toLowerCase() === 'latest-beta')
        return supportedReleases(releases)[0]?.version;
    return s;
}

function compareVersions(a: number[], b: number[]): number {
    for (let i = 0; i < Math.max(a.length, b.length); i++) {
        const d = (a[i] ?? 0) - (b[i] ?? 0);
        if (d !== 0)
            return d;
    }
    return 0;
}

/** The newest Prog8 jar in a folder, by the version in its name. */
export function newestJar(folder: string, platform: Platform): string | undefined {
    return platform.readDirectory(folder)
        .filter(f => /^prog8(c|compiler).*\.jar$/i.test(f))
        .sort((a, b) => compareVersions(jarVersion(b) ?? [], jarVersion(a) ?? []))
        .map(f => path.join(folder, f))[0];
}

function pathFolders(platform: Platform): string[] {
    const key = Object.keys(platform.env).find(k => k.toUpperCase() === 'PATH') ?? 'PATH';
    return (platform.env[key] ?? '').split(path.delimiter).map(f => f.trim().replace(/^"|"$/g, '')).filter(f => f.length > 0);
}

function onPath(names: string[], platform: Platform): string | undefined {
    for (const folder of pathFolders(platform))
        for (const name of names) {
            const file = path.join(folder, name);
            if (platform.exists(file) && !platform.isDirectory(file))
                return file;
        }
    return undefined;
}

/**
 * The Prog8 compiler: the setting (a jar, its folder or a launcher), PROG8C, the shared cache the debugger's own
 * tests use, the extension's download, a prog8c launcher on the PATH, then a prog8c jar in a PATH folder.
 */
export function findProg8c(settings: ToolSettings, platform: Platform): { file?: string; problem?: ToolProblem } {
    const setting = settings.compilerPath.trim();
    if (setting) {
        const file = platform.isDirectory(setting) ? newestJar(setting, platform) : setting;
        if (file && platform.exists(file))
            return { file };
        return { problem: { tool: 'prog8c', message: `The Prog8 compiler isn't at '${setting}' (bitMagicX16Prog8.compilerPath).` } };
    }

    // a version chosen in the settings is the extension's own download of it, and nothing else
    if (settings.version) {
        const jar = settings.versionFolder ? newestJar(settings.versionFolder, platform) : undefined;
        if (jar)
            return { file: jar };
        return { problem: { tool: 'prog8c', downloadable: true, message: `Prog8 ${settings.version} (bitMagicX16Prog8.prog8Version) isn't downloaded yet.` } };
    }

    const fromEnvironment = platform.env.PROG8C;
    if (fromEnvironment && platform.exists(fromEnvironment))
        return { file: fromEnvironment };

    const localAppData = platform.env.LOCALAPPDATA;
    const caches = [
        ...(localAppData ? [path.join(localAppData, 'BitMagic', 'Prog8', prog8Version, jarName)] : []),
        settings.downloadedJar,
    ];
    const cached = caches.find(f => platform.exists(f));
    if (cached)
        return { file: cached };

    const launcher = onPath(platform.isWindows ? ['prog8c.cmd', 'prog8c.bat', 'prog8c.exe', 'prog8c'] : ['prog8c'], platform);
    if (launcher)
        return { file: launcher };

    for (const folder of pathFolders(platform)) {
        const jar = newestJar(folder, platform);
        if (jar)
            return { file: jar };
    }

    return { problem: { tool: 'prog8c', message: 'The Prog8 compiler isn\'t installed (or isn\'t on the PATH).' } };
}

/** Places Java might be, most likely first: the setting, JAVA_HOME, the PATH, then the usual Windows JDK folders, newest first. */
export function javaCandidates(settings: ToolSettings, platform: Platform): string[] {
    const exe = platform.isWindows ? 'java.exe' : 'java';
    const candidates: string[] = [];
    const setting = settings.javaPath.trim();
    if (setting)
        candidates.push(platform.isDirectory(setting) ? path.join(setting, 'bin', exe) : setting);
    if (platform.env.JAVA_HOME)
        candidates.push(path.join(platform.env.JAVA_HOME, 'bin', exe));
    const fromPath = onPath([exe], platform);
    if (fromPath)
        candidates.push(fromPath);

    if (platform.isWindows) {
        const roots = [platform.env.ProgramFiles ?? 'C:\\Program Files', platform.env.LOCALAPPDATA ? path.join(platform.env.LOCALAPPDATA, 'Programs') : undefined]
            .filter((r): r is string => !!r);
        for (const root of roots)
            for (const vendor of ['Eclipse Adoptium', 'Java', 'Microsoft', 'Zulu', 'Amazon Corretto', 'BellSoft', 'Semeru', 'OpenJDK']) {
                const folder = path.join(root, vendor);
                for (const jdk of platform.readDirectory(folder).sort().reverse())
                    candidates.push(path.join(folder, jdk, 'bin', exe));
            }
    }

    return [...new Set(candidates)].filter(c => platform.exists(c));
}

/** The first Java that's new enough, or the reason there isn't one. */
export async function findJava(settings: ToolSettings, platform: Platform): Promise<{ file?: string; version?: number; problem?: ToolProblem }> {
    const setting = settings.javaPath.trim();
    if (setting) {
        const file = platform.isDirectory(setting) ? path.join(setting, 'bin', platform.isWindows ? 'java.exe' : 'java') : setting;
        if (!platform.exists(file))
            return { problem: { tool: 'java', message: `Java isn't at '${setting}' (bitMagicX16Prog8.javaPath).` } };
    }
    const candidates = javaCandidates(settings, platform);

    const tooOld: string[] = [];
    for (const java of candidates) {
        const text = await platform.javaVersionText(java);
        const version = text ? parseJavaVersion(text) : undefined;
        if (version === undefined)
            continue;
        if (version >= minimumJava)
            return { file: java, version };
        tooOld.push(`Java ${version} (${java})`);
    }

    if (tooOld.length > 0)
        return { problem: { tool: 'java', message: `Prog8 needs Java ${minimumJava} or later, and only ${tooOld.join(', ')} was found.` } };
    return { problem: { tool: 'java', message: `Prog8 needs Java ${minimumJava} or later, which isn't installed (or isn't on the PATH).` } };
}

/** 64tass: the setting (or its folder), TASS64, the PATH, then the folder the debugger's notes suggest. */
export function findTass64(settings: ToolSettings, platform: Platform): { file?: string; problem?: ToolProblem } {
    const exe = platform.isWindows ? '64tass.exe' : '64tass';
    const setting = settings.tass64Path.trim();
    if (setting) {
        const file = platform.isDirectory(setting) ? path.join(setting, exe) : setting;
        if (platform.exists(file))
            return { file };
        return { problem: { tool: 'tass64', message: `64tass isn't at '${setting}' (bitMagicX16Prog8.tass64Path).` } };
    }

    const candidates = [
        platform.env.TASS64,
        onPath([exe], platform),
        platform.env.LOCALAPPDATA ? path.join(platform.env.LOCALAPPDATA, 'Programs', '64tass', exe) : undefined,
    ];
    const found = candidates.find((c): c is string => !!c && platform.exists(c));
    if (found)
        return { file: found };
    return { problem: { tool: 'tass64', message: 'Prog8 needs the 64tass assembler (1.58 or later), which isn\'t installed (or isn\'t on the PATH).' } };
}

/** Everything at once, for the check when a Prog8 workspace opens and for building. */
export async function checkTools(settings: ToolSettings, platform: Platform = machine): Promise<ToolCheck> {
    const result: ToolCheck = { problems: [] };

    const prog8 = findProg8c(settings, platform);
    result.prog8c = prog8.file;
    const version = prog8.file ? jarVersionText(prog8.file) : undefined;
    if (prog8.problem)
        result.problems.push(prog8.problem);
    else if (version && !isSupported(version))
        result.problems.push({ tool: 'prog8c', warning: true, message: `The Prog8 compiler found is ${version}, which the debugger doesn't support (it supports ${supportedText}).` });
    else if (version && version !== prog8Version)
        result.problems.push({ tool: 'prog8c', info: true, message: `Using Prog8 ${version}. The debugger is tested with ${prog8Version}; other versions, betas especially, may write the files it reads differently.` });

    // a launcher runs its own Java
    if (!prog8.file || /\.jar$/i.test(prog8.file)) {
        const java = await findJava(settings, platform);
        result.java = java.file;
        result.javaVersion = java.version;
        if (java.problem)
            result.problems.push(java.problem);
    }

    const tass = findTass64(settings, platform);
    result.tass64 = tass.file;
    if (tass.problem)
        result.problems.push(tass.problem);

    return result;
}
