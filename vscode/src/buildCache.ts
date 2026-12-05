// Whether a build is still current, so F5 needn't compile again: each build leaves a stamp saying how it was
// compiled (the arguments and the compiler) and when, and the .asm names the program's source files. If none of them
// has changed since, the build stands. A background build that's current is copied into the build folder.

import * as crypto from 'crypto';
import * as fs from 'fs';
import * as path from 'path';
import { asmSources } from './asmSymbols';

interface Stamp {
    /** How it was compiled. */
    key: string;
    /** When the compile started (ms since 1970): a source changed after that means it's out of date. */
    started: number;
    /** The program's source files, absolute. */
    sources: string[];
}

/** The stamp next to a build's .prg. */
export function stampFile(folder: string, stem: string): string {
    return path.join(folder, stem + '.p8build.json');
}

/** The folder a program's background build goes in, under the background builds' folder. */
export function backgroundFolderFor(root: string, program: string): string {
    const key = process.platform === 'win32' ? path.normalize(program).toLowerCase() : path.normalize(program);
    return path.join(root, crypto.createHash('sha1').update(key).digest('hex').slice(0, 12));
}

/** How a build was compiled: the same key means the same build from the same sources. */
export function buildKey(prog8c: string, args: string[]): string {
    let compiler = prog8c;
    try {
        compiler += ' ' + fs.statSync(prog8c).mtimeMs;
    } catch {
        // a launcher on the PATH
    }
    return JSON.stringify([compiler, ...args]);
}

/** Records a build that's just succeeded, from the sources its .asm names. */
export function writeStamp(program: string, folder: string, key: string, started: number) {
    const stem = path.basename(program, path.extname(program));
    const asm = fs.readFileSync(path.join(folder, stem + '.asm'), 'utf8');
    const sources = asmSources(asm).map(s => path.resolve(path.dirname(program), s));
    const stamp: Stamp = { key, started, sources };
    fs.writeFileSync(stampFile(folder, stem), JSON.stringify(stamp));
}

/** Whether a folder holds a build of a program made the same way, with no source changed (or gone) since. */
export function isCurrent(program: string, folder: string, key: string): boolean {
    const stem = path.basename(program, path.extname(program));
    try {
        const stamp = JSON.parse(fs.readFileSync(stampFile(folder, stem), 'utf8')) as Stamp;
        if (stamp.key !== key || !Array.isArray(stamp.sources) || !stamp.sources.length)
            return false;
        for (const file of ['.prg', '.asm', '.p8vars'])
            if (!fs.existsSync(path.join(folder, stem + file)))
                return false;
        return stamp.sources.every(s => fs.statSync(s).mtimeMs < stamp.started);
    } catch {
        return false;
    }
}

/**
 * Copies a program's build to another folder: everything named after it, stamp included. The listing the debugger
 * made for the old build (.lines.list) is removed, so it makes one for this.
 */
export function copyBuild(program: string, from: string, to: string) {
    const stem = path.basename(program, path.extname(program));
    fs.mkdirSync(to, { recursive: true });
    fs.rmSync(path.join(to, stem + '.lines.list'), { force: true });
    for (const f of fs.readdirSync(from))
        if (f.startsWith(stem + '.') && !f.endsWith('.lines.list'))
            fs.copyFileSync(path.join(from, f), path.join(to, f));
}
