# BitMagic X16 Prog8

Debug [Prog8](https://github.com/irmen/prog8) programs for the Commander X16 in VS Code, at the level of the Prog8 source. Programs are compiled with Prog8 and run on the [BitMagic](https://bitmagic.org) emulator.

- **Breakpoints** on Prog8 lines, with conditions (`i == 5`), hit counts and log points (`i={i}`). `%breakpoint` in your program stops too.
- **Stepping** by Prog8 line: into, over and out. Calls into the Prog8 library (`txt`, `floats` and so on) are run through, or stepped into with its source if you turn that on.
- **The call stack** of subroutines, each with its line. Library and ROM frames are shown too, greyed out, with the disassembly.
- **Variables** with their real types: bytes and words signed or not, longs, floats, bools, strings (PETSCII or ISO), arrays (paged, split word arrays put back together), pointers and structs. The subroutine's own (and its parents', for nested subroutines), its block's, the other blocks', constants, and the `cx16.r0` to `r15` registers. Change them while stopped.
- **Watches and hovers** take Prog8 expressions: `points[i].x`, `ptr^^`, `total as uword * 2`, `lsb(w)`, `len(name)`, with Prog8's rules (byte arithmetic wraps as it does on the X16).
- **Stop on a BRK** at the Prog8 line it was on, with the call stack and variables as they were.
- **The X16 Screen** tab shows the display and takes your typing, and the **X16 Prog8 Live** view shows where the program is and its block variables while it runs.
- Compiler errors and warnings go in the Problems view.
- **Hovers on subroutines** (`txt.print`, your own) show their declaration and the comments that describe them, on variables their type, and on constants their value; **Go to Definition** (`F12`) opens them, in your files or the library's source.
- **Hovers on registers and ROM routines** (`cx16.VERA_CTRL`, `cbm.CHROUT`) show their address, and with the X16 Reference installed `Ctrl+F1` opens their entry.
- BitMagic's own views (memory, VERA layers, sprites, palette and the rest) work alongside, as they do for assembler.

## Getting started

You need Java 17 or later and the [64tass](https://sourceforge.net/projects/tass64/) assembler (1.58 or later), as Prog8 itself does. The extension finds them on the PATH (and Java in the usual install folders), or set `bitMagicX16Prog8.javaPath` and `bitMagicX16Prog8.tass64Path`. When a folder with `.p8` files opens, it tells you straight away if anything is missing or too old. If the Prog8 compiler isn't there, it offers to download Prog8 12.3.5; it never downloads Java or 64tass.

Open a folder with a `.p8` file and press F5, or use **Debug Prog8 File on the X16** from the editor's run button. Or run **X16 Prog8: Create X16 Prog8 Project** for a program to try it on; with no folder open, the Explorer has a button for it too.

The extension compiles with `-target cx16 -noopt` (plus `-dumpvars` and `-asmlist`, which the debugger reads) into a `build` folder next to the program, then debugs the result. If nothing has changed since the last build, it starts straight away without compiling, and if the program was compiled in the background when you saved (`bitMagicX16Prog8.compileOnSave`), it uses that build rather than compiling again.

### The project file

A project's settings go in `prog8.bitmagic.json`, next to its main Prog8 file, which opens in a settings page: what to build (`source`, `compilerArgs`, `optimise`), how to debug it (`stopOnEntry` and the rest below), and the X16 it runs on (the SD card's files, what memory starts as, the ROM). It's a BitMagic project file with the Prog8 settings in `debugMode.settings`:

```json
{
    "debugMode": {
        "package": "BitMagic.X16Prog8.Debugger",
        "settings": { "source": "main.p8", "stopOnEntry": true }
    },
    "sdCardFiles": [ { "source": "data/*.bin" } ]
}
```

*Create X16 Prog8 Project* writes one, and *Open Project Settings* offers to in a folder without one. With a project file, its settings are used instead of the `compilerArgs`, `optimise` and `stepIntoLibrary` settings, so the project builds the same anywhere.

### launch.json

With a project file, a configuration only needs to name it; its own settings win over the project's:

```json
{
    "type": "prog8",
    "request": "launch",
    "name": "Debug on the X16",
    "project": "${workspaceFolder}/prog8.bitmagic.json"
}
```

| Option | |
|---|---|
| `program` | The Prog8 file to compile, or a `.prg` the extension built before. The project's `source` if not given. |
| `project` | A `prog8.bitmagic.json`, or a BitMagic `project.json` to take only the ROM, SD card and so on from. The `prog8.bitmagic.json` in the program's folder or one above if not given. |
| `compile` | Compile first (default true). |
| `compilerArgs` | Extra prog8c arguments, after the project's (or the `bitMagicX16Prog8.compilerArgs` setting's). |
| `optimise` | Let Prog8 optimise (default the project's, or the `bitMagicX16Prog8.optimise` setting, off). |
| `outputFolder` | Where the `.prg` and the rest go; `build` next to the program by default. |
| `stopOnEntry` | Stop on `main.start`'s first line. |
| `run` | Load the program at BASIC's READY and RUN it (default true). |
| `onProgramEnd` | `ready` (default) or `terminate` when the program ends. |
| `stepIntoLibrary` | Step into the Prog8 library rather than running through it. |
| `breakpointDirectives` | Stop at `%breakpoint` (default true). |
| `renderOnStop` | Draw the whole screen when stopping, so output shows straight away (default true). |
| `romFile` | The ROM to use, if not BitMagic's. |
| `sourceFolder` | Where to find sources the build's paths don't find. |

## Help on subroutines, variables and constants

Hovering over a call to a subroutine shows its declaration and the comments that describe it: the comment on its line, the comment lines that start its body (the library's `; ---- prints a string` style), or the comment lines just above it. That works for the library's (`txt.print`, `diskio.load`) and your own. Variables show their declaration (so their type), a parameter says which subroutine it belongs to, and a constant shows its value as Prog8 worked it out: `const ubyte startXpos = boardOffsetX + 3` gives `= 17 ($11)`. *Go to Definition* (`F12`, or `Ctrl+click`) opens the declaration: in your file, or in the library's source, which the extension writes with `prog8c -libdump` the first time it's needed.

## Registers and ROM routines

Hovering over a memory-mapped variable or ROM routine shows its declaration and address: the library's (`cx16.VERA_CTRL`, `cbm.CHROUT`, `cx16.r0`) and your own (`&ubyte ctrl = $9F25`, `extsub $FFD2 = ...`). They come from Prog8's output: the extension compiles a program in the background when a main file is opened and whenever one of its files is saved, so a new declaration shows once you save. That takes a second or two, as Prog8 starts Java each time; the compiler's errors and warnings go in the Problems view as it does. The output goes in the extension's own storage, so it never touches the `build` folder or a running debug session. Turn it off with `bitMagicX16Prog8.compileOnSave`, and the hovers then come from your last build.

With the [X16 Reference](https://marketplace.visualstudio.com/items?itemName=yazwh0.bitmagic-x16documentation) extension installed, the hover adds the entry for what's at that address in the X16 Programmer's Reference Guide, and `Ctrl+F1` opens it beside your code: `cbm.CHROUT` opens the KERNAL's CHROUT, `cx16.VERA_CTRL` VERA's CTRL register.

## Commands and settings

| Command | |
|---|---|
| Debug Prog8 File on the X16 | Compile the open Prog8 file and debug it. Also on the editor's run button. |
| Run Prog8 File on the X16 | The same, without debugging. |
| Compile Prog8 File | Just compile, with the messages in the Problems view. |
| Show the X16 Screen | Open the X16 Screen tab. |
| Choose Prog8 Version | Pick the Prog8 to build with from its GitHub releases, betas included. |
| Check Tools (Java, 64tass, Prog8) | Say what was found and what's missing. The same check runs when a folder with `.p8` files opens. |
| Create X16 Prog8 Project | Write a `main.p8`, its `prog8.bitmagic.json`, a `launch.json` and `.gitignore` into a folder, to try it on, and a `cspell.json` with Prog8's words (`ubyte`, `asmsub` and the rest) so Code Spell Checker doesn't flag them. Also in the Explorer when no folder is open. |
| Open Project Settings | Open the project's `prog8.bitmagic.json` in its settings page, offering to create one if there isn't one. Also in the Explorer's menu on the file, and at the top of it when it's open as JSON. |
| Open Project Settings as JSON | Open the project file as text, from its settings page. |

| Setting | |
|---|---|
| `bitMagicX16Prog8.compilerPath` | A `prog8c-*-all.jar`, the folder it's in, or a `prog8c` launcher. If empty: `PROG8C`, a downloaded copy, `prog8c` on the PATH, or else the extension offers to download it. |
| `bitMagicX16Prog8.prog8Version` | A dropdown of the Prog8 to build with, downloaded as soon as it's set: the tested 12.3.5, the latest release, the latest including betas, or a particular release. The debugger supports 12.3.1 and later, including the 14.0 betas. `compilerPath` wins if set. |
| `bitMagicX16Prog8.prog8VersionOther` | The version to use when `prog8Version` is *Other*, typed in: eg a release newer than the extension. |
| `bitMagicX16Prog8.javaPath` | Java (or a JDK folder). If empty: `JAVA_HOME`, the PATH, then the usual install folders. |
| `bitMagicX16Prog8.tass64Path` | 64tass (or its folder). If empty: `TASS64`, then the PATH. |
| `bitMagicX16Prog8.compilerArgs` | prog8c arguments for every build, eg `["-srcdirs", "lib"]`. |
| `bitMagicX16Prog8.optimise` | Let Prog8 optimise (default false). |
| `bitMagicX16Prog8.compileOnSave` | Compile in the background when a file is saved, for hovers and the Problems view (default true). |
| `bitMagicX16Prog8.stepIntoLibrary` | Step into the Prog8 library (default false). |
| `bitMagicX16Prog8.showRunButtons` | Show the Debug and Run buttons in the editor title for Prog8 files (default true). |
| `bitMagicX16Prog8.openScreen` | Open the X16 Screen tab when a program starts debugging (default true). |
| `bitMagicX16Prog8.debugModePath` | A debugger build to use instead of the extension's, for working on the debugger. |

## Good to know

- Debug without optimisation (the default here). With it, Prog8 inlines small subroutines and turns a call at the end of a subroutine into a jump, so lines and stack frames go missing.
- Even without optimisation Prog8 removes variables nobody uses, and makes variables nobody writes into constants; those show their value and can't be changed.
- A call that's the last thing on its line returns straight to the next line, so stepping out of it stops there.
- An `asmsub` or `%asm` block is one line; step through its instructions in the disassembly view.
- Prog8 subroutines aren't re-entrant, so every variable has one place in memory: the variables of a caller's frame are always its current values.
- The extension also gives `.p8` files basic colouring, comments and brackets. For more, the [Prog8 language extension](https://marketplace.visualstudio.com/items?itemName=sadlogic.prog8-lang) works alongside.

## Requirements

The [BitMagic](https://marketplace.visualstudio.com/items?itemName=yazwh0.bitmagic) extension, which is installed with this one, Java 17+ and 64tass.

## Licence

GPL-3.0, the same as BitMagic.
