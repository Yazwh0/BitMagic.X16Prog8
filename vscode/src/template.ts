// A starter project: a Prog8 program to try the debugger on, and a launch.json. No vscode dependency.
import * as fs from 'fs';
import * as path from 'path';
import { cspellJson, wordList, wordListPath } from './spelling';

export const mainP8 = `; Hello from Prog8 on the Commander X16.
; Set a breakpoint on a line (click left of its number) and press F5.
%import textio
%zeropage basicsafe

main {
    struct Point {
        word x
        word y
    }

    ^^Point corner = ^^Point : [3, 4]
    uword[4] squares
    uword total

    sub start() {
        ubyte i
        for i in 0 to 3 {
            squares[i] = square(i)
            total += squares[i]
        }

        txt.print("hello from prog8\\n")
        txt.print("total ")
        txt.print_uw(total)
        txt.nl()
        txt.print_w(corner.x + corner.y)
        txt.nl()
    }

    sub square(ubyte n) -> uword {
        uword result = n as uword * n
        return result
    }
}
`;

export const launchJson = `{
    "version": "0.2.0",
    "configurations": [
        {
            "type": "prog8",
            "request": "launch",
            "name": "Debug main.p8 on the X16",
            "program": "\${workspaceFolder}/main.p8"
        }
    ]
}
`;

/** VSCode offers to install these when the project is opened without them: this extension, and the X16 docs. */
export const extensionsJson = `{
    "recommendations": [
        "yazwh0.bitmagic-x16prog8",
        "yazwh0.bitmagic-x16documentation"
    ]
}
`;

/** The build output (the .prg, .asm, listings and the debugger's files) is made again on each build. */
export const gitignore = `# made by the build: the .prg, the .asm and listings, and the files the debugger reads
build/
`;

/** Writes the project's files into a folder, leaving any that are already there. */
export function writeProject(folder: string): { written: string[]; skipped: string[] } {
    const files: [string, string][] = [
        ['main.p8', mainP8],
        [path.join('.vscode', 'launch.json'), launchJson],
        [path.join('.vscode', 'extensions.json'), extensionsJson],
        ['.gitignore', gitignore],
        ['cspell.json', cspellJson],
        [path.join(...wordListPath.split('/')), wordList],
    ];

    const written: string[] = [];
    const skipped: string[] = [];
    for (const [name, content] of files) {
        const file = path.join(folder, name);
        if (fs.existsSync(file)) {
            skipped.push(name);
            continue;
        }
        fs.mkdirSync(path.dirname(file), { recursive: true });
        fs.writeFileSync(file, content);
        written.push(name);
    }
    return { written, skipped };
}
