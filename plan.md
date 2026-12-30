# BitMagic.X16Prog8: debugging Prog8 programs in VSCode

Debug [Prog8](https://github.com/irmen/prog8) programs compiled for the Commander X16 (`-target cx16`), at the level of the Prog8 source: breakpoints on Prog8 lines, stepping by line, the call stack of subroutines, and variables shown with their real types. It's built the same way as `BitMagic.X16Basic` and `BitMagic.X16Oscar64`, as a *debug mode* plug-in for BitMagic's debugger (X16D), plus a small VSCode extension.

This plan is written to be picked up cold, so it carries the background as well as the steps. Where it states a Prog8 fact that hasn't been checked on this machine yet, it says so; Phase 0 checks them.

## Background

### BitMagic and debug modes

- BitMagic (`C:\Documents\Source\BitMagic`, a superproject of git submodules) is a Commander X16 toolchain for VSCode: an emulator (X16E, core in hand-written x64 assembly), a debugger (X16D, a DAP server) and the `BitMagic.VSC` extension. See its `CLAUDE.md`, in particular: never commit or push there without an explicit instruction, and Debug builds need MSBuild x64 (the emulator core is a C++/MASM project).
- X16D has a plug-in point, a **debug mode**, in `BitMagic.X16Debugger/BitMagic.X16Debugger/Modes/`:
  - `IX16DebugMode`: `Name`, `ApiVersion` (must equal `DebugModeApi.Version`), `Launch(host, settings)`, `OnSystemBreakpoint(debuggerAddress)` returning a `DebugModeStop`, DAP handlers that return null to fall back to X16D (`SetBreakpoints`, `StackTrace`, `Scopes`, `Variables`, `SetVariable`, `Evaluate`, `Source`), `Step(kind)`, `Continue()`, and `CustomRequest(command, args)` for the `x16Mode` DAP request.
  - `IX16DebugHost`: the `Emulator`, a logger, the project's base path, `NewId()`, `SendEvent()`, `SetSystemBreakpoint(debuggerAddress, set)` (address includes the bank, eg `0x04CC36`), and `RomSymbolsFile(bank)`.
  - Loading: the project's `debugMode` names an `assembly` (a DLL path) or a NuGet `package`, with `settings` passed to the mode.
  - When a system breakpoint is the mode's and it says carry on, X16D goes straight back into the emulator, so many breakpoints are cheap.
  - `X16D --headless` runs without the emulator window (for tests).
- X16D's custom responses are PascalCase (`Display`, `Result`): read them that way from TypeScript.

### The reference implementations

- **`C:\Documents\Source\BitMagic.X16Oscar64`** is the closest match and the one to copy from first: a compiled language, native 6502 code, a call stack by JSR return addresses, typed variables, an expression evaluator, a compile step in the extension, a TestData tool that compiles test programs and snapshots them on the emulator. Read its `plan.md` (especially the Phase 0 findings and Phase 2 notes: system breakpoints on demand, starting the program at READY via EXEC typing `RUN`, BRK handling, stepping into assembler).
- **`C:\Documents\Source\BitMagic.X16Basic`** is the original, with the layout both follow: `src/<Lib>` (no BitMagic dependency), `src/<Lib>.Debugger` (references `BitMagic.X16Debugger` with `Private="false" PrivateAssets="all"`, or the NuGet package with `ExcludeAssets="runtime"`), `tests/` (unit, emulator, DAP via `DapClient`), `vscode/`, `Directory.Build.props` with `UseLocalBitMagic`, `.github/workflows/workflow.yml` with trusted publishing, GPL-3.0.

### What Prog8 gives a debugger

From the Prog8 docs (`compiling.html`, `programming.html`, `technical.html`, read 2026-12-01). Not yet checked against a real build.

Releases and tools:
- Latest stable: **v12.3.5** (29 Oct 2026). Latest pre-release: v14.0-BETA4 (22 Nov 2026, `prog8c-14.0-BETA4-all.jar`); the online docs describe 14.0. There's an old `C:\Documents\Source\prog8compiler-10.2.1-all.jar` on this machine; don't target it.
- Needs Java 17+ and 64tass 1.58.0+. **Neither Java nor 64tass is installed here.** Ask the user before installing or running downloaded tools.

Output for the cx16 target:
- `<stem>.asm`, assembled by 64tass into the PRG. **The original Prog8 source lines are included as comments by default** (`-nosourcelines` turns them off). The comment format isn't documented: Phase 0.
- `-asmlist` adds `<stem>.list`, the 64tass listing: addresses and bytes per asm line.
- `<stem>.vice-mon-list`: VICE monitor commands with the labels (and `%breakpoint` entries). Label format not documented: Phase 0. Expect scoped names such as `main.start.counter`.
- `<stem>.bankedcalls` when banked calls are used.
- No debug info file (no types, no line table). `.p8ir` is only written for the `virtual` target.
- `-dumpsymbols` prints variable declarations and subroutine signatures; `-dumpvars` prints the program's variables. Both go to the console, format undocumented. If they carry types they may save parsing the source: Phase 0.
- `-noopt` turns optimisation off. `-breakinstr brk|stp` puts a real instruction at each `%breakpoint`.

Runtime model (6502 targets):
- **All variables are static**: no heap, no stack frames. Parameters are variables scoped to their subroutine. **Subroutines aren't re-entrant and recursion isn't supported.** So every variable, local or not, has one fixed address, valid in every frame; outer frames show the same values (true for Prog8, as each subroutine has its own variables).
- Variables not in zero page go in a BSS section, zeroed at startup; initialised arrays are in the image. `-varshigh <bank>` puts them at `$A000` in a HIRAM bank (no auto switching: the reader must select that bank), `-varsgolden` in `$0400-$07FF`, `-varsaddress` anywhere.
- Zero page: `%zeropage` (default `kernalsafe`; also `floatsafe`, `basicsafe`, `full`, `dontuse`), `@zp` variables. cx16 virtual registers R0 to R15 are always in zero page (`$02` upwards on the X16).
- Parameter passing: one byte in A, two bytes in A and Y, one word or pointer in A/Y; long and float parameters, and other combinations, are stored by the caller into the variables. Register parameters are stored into their variables in the subroutine's prologue, so a breakpoint on the first line must come after that (Phase 0: check that the first source line's code starts after the store).
- Returns: byte or bool in A, word in A/Y, long in R14/R15, float in FAC1; multiple returns in A, Y and R15 downwards.
- Start: `%launcher basic` (default) puts a BASIC `SYS` stub at `$0801`; `main.start` is at the start of the code. `%launcher none` and `%address` change that.
- `asmsub`/`extsub` (assembly and ROM routines with register parameters), inline `%asm` blocks: no Prog8 lines inside, treat as assembler.
- `%breakpoint` emits a NOP (or the `-breakinstr` instruction) and a monitor-list entry.

Types (sizes to confirm in Phase 0): `bool` (1 byte, 0/1, assumed), `ubyte`, `byte`, `uword`, `word`, `long` (4 bytes), `float` (5-byte CBM/MFLPT format, not IEEE), `str` (zero-terminated, in the target's default encoding: PETSCII or ISO on the X16, prefixes like `iso:` choose), arrays of each, **split word arrays** (an LSB byte array and an MSB byte array, `&<`/`&>` give each; whether split is the default in the pinned version is a Phase 0 question), pointers (`^^type`, 2 bytes), structs (12.x and later: layout to check), `const` (no storage; value from the source or `-dumpsymbols`), aliases.

## Goals

1. Breakpoints on Prog8 lines, with conditions, hit counts and log points. `%breakpoint` lines act as breakpoints too.
2. Stepping by Prog8 line: into (into a called Prog8 subroutine), over and out.
3. The call stack of subroutines, each with the line it's on.
4. Variables by scope: the current subroutine's parameters and locals, its block's variables, other blocks' (and libraries') as globals; shown by type, including floats, strings, arrays (paged, split word arrays put back together), pointers and structs.
5. Watches and hovers taking Prog8 expressions: scoped names (`counter`, `main.counter`, `cx16.r0`), array elements, struct fields and pointer dereference (as far as the pinned version has them), arithmetic and comparisons with Prog8's type rules.
6. Changing variables while stopped.
7. Stepping into `asmsub`, `%asm` blocks or code without lines hands over to X16D's normal 6502 debugging.
8. A VSCode extension: a `prog8` launch type that compiles (optional) and debugs, Problems from the compiler, the X16 Screen tab. Editing support (syntax colouring) only if no existing Prog8 extension covers it; check the Marketplace first and leave it to that one if there is.

Not at first: `-varshigh` across bank changes beyond selecting the bank to read, banked calls (`.bankedcalls`), the `-newcodegen` backend, optimised builds beyond what the line map survives.

## Plan

### Phase 0: confirm the facts (do this first)

- **Pick the version.** Pin the latest stable (v12.3.5) unless 14.0 is final by then, in which case pin that. Write down why. Keep everything that reads compiler output tolerant, as the formats aren't documented and will change.
- With the user's go-ahead: install a JDK 17+ (or have the user do it), get 64tass 1.58+ and the pinned `prog8c-*-all.jar`, and compile test programs for `-target cx16`, once with `-noopt -asmlist` and once with `-asmlist` alone:
  - `types.p8`: every type as block variables and subroutine locals: bool, ubyte, byte, uword, word, long, float, str (PETSCII and `iso:`), byte, word (split and not) and float arrays, a pointer, a struct, a const, a `@zp` variable;
  - `calls.p8`: subroutines with 0, 1 byte, 2 bytes, 1 word, long, float and several parameters, return values, nested calls three deep, a subroutine inside a subroutine, a call into a second block and into a library (`txt`, `floats`);
  - `flow.p8`: `if`/`else`, `for`, `while`, `repeat`, `when`, `goto`, an inlined subroutine, `%breakpoint`, an `asmsub` and an inline `%asm` block;
  - a build with `-varshigh 1` and one with `%zeropage full`.
- Check:
  - the source line comments in the `.asm`: format, whether every statement gets one, file paths, and how they line up with the `.list` addresses (does the code for a line start at the first instruction after its comment; are there lines with several runs, loops coming back to their header);
  - the `.list` format (64tass `-L`): address column, how `.proc`/`.block` scopes and macros show;
  - the `.vice-mon-list` labels: `al C:xxxx .name` form, scoping of locals and parameters, whether every variable is there (including BSS and zero page);
  - what `-dumpsymbols` and `-dumpvars` print: do they give every variable's type, array length, split-ness and scope? If so, use them for types; if not, plan the declaration parser;
  - the prologue for register parameters, and where the first line's code starts;
  - how `jsr`+`rts` tail calls, inlining and `-noopt` change the line map and the stack;
  - the float bytes against `floats.print_f` (or `-bytes2float`), split arrays' layout, bool and long sizes, struct field offsets;
  - BSS: is it zeroed before `main.start`'s first line, so values aren't junk at stop on entry.
- Run the programs on the BitMagic emulator headless (copy the Oscar64 TestData tool's approach: boot to READY, copy the PRG to `$0801`, start via the stub) and check values at a few line starts by hand.
- Write up the findings in this file before going on.

### Phase 0 findings (2026-12-01, Prog8 v12.3.5)

Setup: Temurin JDK 21 (winget), 64tass V1.60.3243+ built from the official SVN trunk with MSVC (SourceForge refuses scripted downloads; installed in `%LOCALAPPDATA%\Programs\64tass`, on the user PATH), `prog8c-12.3.5-all.jar` in `%LOCALAPPDATA%\BitMagic\Prog8\12.3.5`. Test programs in `tests/programs`: `types.p8`, `calls.p8`, `flow.p8`, `structs.p8`, built into `tests/programs/out/<name>_noopt` (`-noopt -asmlist`) and `<name>_opt` (`-asmlist`), plus `calls_high` (`-varshigh 1`). Run on the emulator through x16m with throwaway projects in `tests/programs/phase0` (`sdCardFiles` plus `autobootFile`). Every value checked matched the source: ubyte, word, uword, pointer, zero page and BSS variables, 5-byte floats (scalars and arrays), split and `@nosplit` word arrays, string bytes, parameters in nested calls three deep.

Version: **pin 12.3.5** (the stable release; 14.0 is a beta). Revisit when 14.0 is final.

Update 2026-12-30: 14.0 is final (5 Dec 2026) and is now the pinned version; 12.3.1 and later still work. Its new struct variables (`Node n`) aren't in `-dumpvars`: they're all in `prog8_struct_instances_bss` (or `prog8_struct_instances`, with initial values) at the end of the `.asm`, named after their scope (`p8b_main_p8s_start_p8i_n`), so they're read from there.

What the compiler gives, and where:

- **Line table: `; source: <file>:<line>   <text>` comments in the `.asm`**, on by default, one before the code of every statement. Library code has them too, as `library:/prog8lib/cx16/syslib.p8:2027`; `-libdump <dir>` writes those files out, so the debugger can show library source. A line's code is the instructions from its comment to the next comment.
  - Declarations without code (`ubyte i`, block variables, `struct`) get comments that are followed straight away by another comment: no code, skip them.
  - A subroutine's declaration comment (`sub oneByte(ubyte b) {`) comes before its `.proc` label and the prologue that stores register parameters; its first statement comes after the prologue. So a breakpoint on the first statement sees the parameters.
  - Lines come out of order and repeat: `when` branches are placed after the `else`; a `while` gets a second comment for its jump back; a `for`'s increment and test are counted as the last body line. Loops come back to a lower address on the same or an earlier line.
  - An `%asm {{ }}` block is one line (the `%asm` line) covering its instructions. `%breakpoint` is a label (`_prog8_breakpoint_N`) on the next line's code, and is also a `break $addr` in the `.vice-mon-list`.
- **Addresses: the 64tass listing.** `-asmlist`'s `.list` drops comment-only lines, so it can't be matched to the comments directly. **Re-running 64tass with `--line-numbers`** gives the `.asm` line number on every listing line and a byte-identical PRG. The command Prog8 used is the listing's third line (`; 64tass --cbm-prg ... out\x\x.asm`): take it, drop `--list`/`--output`/the label options, add `--line-numbers --list=...`. That's the line table builder: `.asm` line numbers of each `; source:` comment, then the first address in the numbered listing after it.
- **Symbols: `.vice-mon-list`**, `al <hex> .p8b_main:p8s_start:p8v_lFloat` (scopes joined by `:`). It only has labels, not zero page variables (those are `=` equates), so the zero page addresses come from `-dumpvars` or the `.asm` (`p8v_lWord = 53 ; zp word`).
- **Types: `-dumpvars`** prints every variable the program allocated, with its type and assembler name (the same names as the labels): zero page ones with their address (`$35 word p8b_main.p8s_start.p8v_lWord`), the rest without (`float p8b_main.p8s_start.p8v_lFloat`), arrays as `ubyte[]`, `uword[] (split)` or `uword[]`, pointers as `^^ubyte` or `^^p8b_main.p8t_Point`. It goes to stdout and the compile still writes all the files, so one compile with `-dumpvars` gives everything. It doesn't give array lengths (count them from the `.asm` data or the listing's label spacing: `.fill N`, `.byte` lists, the `_words :=` list for split arrays) or consts (in the `.asm` as `p8c_LIMIT = 10`).
- **Structs**: defined in the `.asm` as `p8b_main.p8t_Point .struct f0,f1,...` with one field per line in declaration order (`p8v_x .sint`, `p8v_colour .byte`), packed with no padding. `.byte` covers ubyte and bool, so the exact field types come from the source's `struct` declaration, checked against the asm sizes. Instances are `.dstruct` data in `prog8_struct_instances` (initialised) or `.fill` in `prog8_struct_instances_bss`. `-dumpsymbols` lists `struct Point` without fields: not useful.
- `-dumpsymbols` gives declarations and subroutine signatures, but no addresses; `-dumpvars` is the better source.

Runtime facts:

- **Even `-noopt` removes unused variables and turns variables nobody writes into consts** (INFO messages: `removing unused variable 'gBool'`, `variable 'gWord' is never written to and was made const`). Such variables have no storage; show consts with their value from the `.asm`, and say a removed variable was optimised away.
- Entry: the BASIC stub at `$0801` `SYS`es `prog8_entrypoint`, which saves SP, runs `p8_sys_startup.init_system`/`init_system_phase2`, sets ROM bank 4, `jsr p8b_main.p8s_start`, then `jmp p8_sys_startup.cleanup_at_exit`. `main.start` itself begins with `jsr prog8_lib.program_startup_clear_bss` and `jsr p8b_main.prog8_init_vars` (one per block) **before its first statement**: so on `start`'s first line BSS is cleared and variables are set. The return address of `start`'s JSR (in `prog8_entrypoint`) is where the program has finished; `sys.exit` ends through `cleanup_at_exit` too, so a system breakpoint there catches both.
- Register parameters are copied into variables by the callee's prologue (`; simple int arg(s) passed via cpu register(s)`); long, float and multi-parameter calls are stored by the caller. All have fixed addresses and keep their values after the call: outer frames' variables are always readable.
- The call stack is plain JSR return addresses. Seen: inner ($0997), middle ($0985), outer ($0970), start ($089B), `prog8_entrypoint` ($0826), then BASIC's `SYS`.
- Optimised build (no `-noopt`): `inline` subroutines and small subroutines (`noParams`) are inlined (their lines vanish), and a trailing call becomes `jmp` (the line and its frame vanish: `txt.nl()` at the end of `start`). Most lines and variables remain. So `-noopt` for debugging, but an optimised build is still usable.
- Temporaries the compiler makes (`p8_label_gen_15_tempv = 94`) are in zero page too; hide them.
- `-varshigh N`: BSS labels are at `$A000` upwards (no bank in the label file); the `.asm` has `PROG8_VARSHIGH_RAMBANK = N`. Read those through RAM bank N.
- BitMagic: in `sdCardFiles`, `dest` is a **folder**, so `"dest": "types.prg"` put the file at `types.prg\types.prg` and `autobootFile` gave `?FILE NOT FOUND`. Leave `dest` out to put it in the root. (Very likely the same cause as the Oscar64 plan's autoboot note.)
- Toolchain on Windows: SourceForge blocks scripted downloads of 64tass, so the extension and CI can't fetch it automatically from there. Options: the user installs it, or we build it (as here), or find another source. Decide in Phase 4.

### Phase 1: the library (`src/BitMagic.X16Prog8`, no BitMagic dependency)

**Done** (2026-12-01). 113 tests in `tests/BitMagic.X16Prog8.Tests`, all passing.
- `Build/`: `AsmFile` (source comments, scopes, sections, equates, data labels with sizes, `.struct`s, the `-varshigh` bank), `Listing` (a `--line-numbers` listing; `Listing.Make` runs 64tass with the command from Prog8's own listing and checks the PRG comes out the same), `LabelFile`, `VarsDump`, `Prog8Compiler` (compiles with `-dumpvars -asmlist`, saves the dump as `<stem>.p8vars` with the compiler's working folder, makes `<stem>.lines.list`; `EnsureLineListing` for a build made elsewhere), `ToolLocator` (Java, 64tass, the pinned jar).
- `Prog8Program`: blocks, subroutines (innermost by address), the line table (statement ranges, plus entry ranges for prologues), variables and constants with types, structs (field types from the source declaration, falling back to the asm directives), `%breakpoint`s, the entry point, `Lookup` by scope, `ResolveSource` (compiler folder, source folders, by name; `library:/` from a `-libdump` folder).
- `CallStack.Walk` by JSR return addresses, checked against the callee; the last frame is the entry point.
- `Values/`: `P8Value` (split word array elements are lvalues in two places; banked addresses), `Mflpt` (5-byte floats), `TextEncoding` (PETSCII as Prog8 writes it, ISO, screen codes), `ValueFormatter` (text, children, paging).
- `Expressions/`: lexer and parser for Prog8 expressions (`and or xor not`, `as`, `^^`, `.field`, `[]`, `&`, `$`/`%` numbers, `'c'`, `lsb msb mkword len sizeof abs`), an evaluator with Prog8's rules (no promotion, wrapping at the type's size, written numbers take the other side's type, constant folding at full size), `Assign`, and `ScopeContext`.
- `tests/BitMagic.X16Prog8.TestData` compiles the programs in `tests/programs` into `out/<build>/` and takes snapshots (64K, RAM bank 1, registers) on the emulator package; the test project runs it before building.

Found while doing it:
- **`%breakpoint` labels aren't always in the label file.** `_prog8_breakpoint_N` is a 64tass local label, so it belongs to the last ordinary label; when that's one of the compiler's (eg after an `if`) it isn't exported, and Prog8 reports "0 breakpoints". So they're read from the `.asm` and the listing.
- **Block variables' initial values are set in `prog8_init_vars`**, under the declarations' source comments, called from `start`'s prologue. Those lines are left out of the line table, so a declaration has no code.
- **Split word arrays with initial values** are `name_lsb .byte <name_words` with the values in `name_words := ...`; the length comes from that list.
- **`PROG8_VARSHIGH_RAMBANK` is in every program** (startup selects that bank); a `-varshigh` build is told apart by the `* = $a000` after it.
- Source paths in the comments are relative to where the compiler ran (`..\..\x.p8` when it ran elsewhere), so the build records that folder.
- Float struct fields are `.byte` in the `.struct`, so the asm alone can't give struct layouts.
- `-dumpvars` with `-noasm` prints nothing, so it needs the full compile.

Original notes:

- **Build output reader** (see the Phase 0 findings for the formats): joins the `.asm` source line comments and a `--line-numbers` listing's addresses into a line table (file, line to address ranges; address to line), and reads the `.vice-mon-list` labels into a symbol table (scoped name to address). Tolerant of unknown lines.
- **Program model**: blocks, subroutines (start and end address, from labels and the `.proc` scopes in the listing), and their variables with type, size, address, scope and, for arrays, length and split-ness. Types from `-dumpsymbols`/`-dumpvars` if Phase 0 shows they're enough, otherwise a declaration parser over the `.p8` sources (declarations only: `ubyte[10] @zp name = ...`, `sub name(type a, type b) -> type`, `struct`, `const`, `alias`; not a full Prog8 parser).
- **Call stack**: walk the CPU stack's JSR return addresses (return address minus 3 is the JSR), map each to a subroutine and line, check the JSR's target against the callee as the Oscar64 library does, and keep non-Prog8 frames (ROM, library asm) as assembler frames. No frame bases needed: variables are static.
- **Value formatter**: type plus bytes to text and children. Floats from the 5-byte format, strings decoded from PETSCII or ISO, split word arrays read from both halves, arrays paged, pointers and structs expandable.
- **Expression evaluator** for watches and conditions: scoped name lookup (current subroutine, its parents, its block, then fully qualified names), array indexing, struct fields, pointer dereference, arithmetic, comparisons and logic with Prog8's sizes and signedness, and `Assign` for `SetVariable`.
- **TestData tool** (`tests/BitMagic.X16Prog8.TestData`), as in BitMagic.X16Oscar64: compiles `tests/programs/*.p8` with the pinned compiler (`PROG8C` if set, else the jar downloaded once into `%LOCALAPPDATA%\BitMagic\Prog8\<version>`; needs Java and 64tass, from `JAVA_HOME`/PATH and `TASS64` or PATH), runs them on the emulator package and saves snapshots at chosen line visits. Test data isn't committed.
- Unit tests against that output, avoiding fixed addresses (`AddressOf("main.counter")`).

### Phase 2: the debug mode (`src/BitMagic.X16Prog8.Debugger`)

**Done** (2026-12-01), with 13 DAP tests passing (Phase 3). `Prog8DebugMode`, settings (`Prog8Settings`): `program`, `run`, `stopOnEntry`, `onProgramEnd` (`ready`/`terminate`), `renderOnStop`, `sourceFolder`, `libraryFolder` (a `-libdump` folder), `stepIntoLibrary` (default off), `breakpointDirectives` (default on), `tass64` (to make the listing for a build that hasn't one).
- Starting as the Oscar64 mode does (`BasicLauncher`: at READY copy the PRG in and have EXEC type `RUN`). Started: `main.start`'s first line. Finished: `p8_sys_startup.cleanup_at_exit`, where both returning from `start` and `sys.exit` go.
- Stepping is simpler than Oscar64's, as subroutines aren't re-entrant: every step sets system breakpoints on all the line starts it can stop at (the program's, plus the library's with `stepIntoLibrary`) and the return address if that's in a line, and the CPU stack pointer decides: into stops at any new line, over at one in the same or a shallower frame, out at the return address or any line in a shallower frame. A loop line is a new visit each time round.
- A call that's the last instruction of its line returns to the start of the next line, so step out from it lands there (correct, but worth knowing).
- `%breakpoint`s stop with the description `%breakpoint` (the user's own breakpoint there wins if it stops).
- Breakpoints in `.p8` files only; a line without code moves to the next with code; conditions, hit counts and log points as in the other modes.
- Stack: Prog8 frames with source (library frames deemphasised, with source only when `libraryFolder` is set), others subtle with a disassembly address; the bottom frame is "(entry point)".
- Scopes: Locals (the subroutine's own variables and those of subroutines it's nested in), `Block <name>` (its block's variables and constants), Other blocks (qualified), Registers (PC, A, X, Y, SP, RAM bank, R0 to R15). Constants are read only. Memory references carry the RAM bank above 16 bits for `-varshigh` variables.
- BRK in the program stops as an exception at its line, as in the Oscar64 mode (CBINV).
- `CustomRequest("live")`: running, subroutine, source and line, and the program's block variables.
- `ResolveSource` finds `library:/prog8lib/...` in a `-libdump` folder, which writes `prog8lib-<version>/...`. `Prog8Compiler.DumpLibrary` runs it; the TestData tool dumps into `tests/programs/out/lib`.

Copy `Oscar64DebugMode`'s structure. Settings: `program` (the .prg), `outputFolder`/stem for the `.asm`, `.list` and `.vice-mon-list`, `run`, `stopOnEntry`, `onProgramEnd` (`ready`/`terminate`), `renderOnStop`, `sourceFolder`.

- Starting: at READY copy the PRG in and type `RUN` through EXEC (as the Oscar64 mode does); a system breakpoint on `main.start`'s first line says it's started, one on its return path says it's finished (Phase 0: find what Prog8's startup does after `main.start` returns, and handle `sys.exit`).
- System breakpoints on demand: the user's breakpoints, and while stepping all line starts (into) or the current subroutine's (over), plus the return address (over, out). Arriving at a later range of the same line with the same stack pointer isn't a new visit.
- Breakpoints with conditions, hit counts and log points; a line with no code moves to the next one; `%breakpoint` lines are added as breakpoints without the user setting them (setting, on by default).
- Stack from the library; Prog8 frames with source, the rest as subtle frames with a disassembly address.
- Scopes: Locals (the subroutine's parameters and variables, including nested subroutines' parents), Block (the current block's variables), Globals (other blocks of the program; library blocks in a collapsed group), Registers (R0 to R15 as words, plus CPU registers and RAM bank). Each value with `evaluateName` and `memoryReference`, hex display.
- `Evaluate` (watch, hover, REPL, falling back to X16D for anything that isn't Prog8) and `SetVariable` through the library.
- Stepping into assembler: step into sets breakpoints where the line's JSRs go into the program's code without lines (`asmsub`, `%asm`), so X16D's 6502 stepping takes over; library and ROM calls run through.
- BRK and `stp` in the program stop as an exception at the Prog8 line, reusing the Oscar64 mode's CBINV approach.
- `CustomRequest("live")` for the live view: where it is and the block variables.

### Phase 3: tests

**Started** (2026-12-01): `tests/BitMagic.X16Prog8.DapTests` (run with `./daptests.sh`, which builds X16D and the mode with MSBuild first), 13 tests: breakpoints with the stack and every scope, step over, into and out, stepping through and into the library, stop on entry, `%breakpoint` and every type in the variables view, watches and `SetVariable` (including a split array element), conditions, hit counts and log points with the program's end, breakpoint placement, a loop line, BRK, and `-varshigh` variables. Still to add: loading the mode from its NuGet package (Phase 5) and the extension's project (Phase 4).

- Unit tests (Phase 1).
- DAP tests (`tests/BitMagic.X16Prog8.DapTests`, `./daptests.sh`): copy `DapClient` and the Oscar64 DAP tests; X16D `--headless` with the TestData programs. Breakpoints with the stack and variables of every type, each kind of step, stepping into an `asmsub`, `%breakpoint`, watches with paging, `SetVariable`, conditions, log points, the program's end, and loading the mode from its NuGet package.
- Note: the x16m MCP server here is the installed tool with its own X16D, so local X16D changes are tested with the DAP tests, not x16m.

### Phase 4: the VSCode extension (`vscode/`)

**Done** (2026-12-01), from BitMagic.X16Oscar64's extension. `bitmagic-x16prog8`, depends on `yazwh0.bitmagic`. Not yet tried in a real VS Code window (F5 from `vscode/` opens `samples/hello`).
- `prog8` debug type: `program` (a `.p8`, or a `.prg` built before), `compile`, `compilerArgs`, `optimise`, `outputFolder` (default `build`), `project`, `stopOnEntry`, `run`, `onProgramEnd`, `stepIntoLibrary`, `breakpointDirectives`, `renderOnStop`, `romFile`, `sourceFolder`.
- Compiling (`compiler.ts`): runs prog8c in the source's folder with `-target cx16 -plaintext -quiet -dumpvars -asmlist -out <folder>` and `-noopt` unless optimising, with 64tass's folder first on the PATH; saves the dump as `<stem>.p8vars` with `# cwd:`. The listing with line numbers is left to the debug mode (`EnsureLineListing`, with the `tass64` setting the extension passes). Messages (`ERROR|WARN file:///path:line:col: text`) go in the Problems view; INFO lines only in the output.
- Tools: prog8c from `bitMagicX16Prog8.compilerPath`, `PROG8C`, the shared cache (`%LOCALAPPDATA%\BitMagic\Prog8\12.3.5`), the extension's download, the PATH, or it offers to download the pinned jar. Java from `javaPath`, `JAVA_HOME`, the PATH, the usual JDK folders. 64tass from `tass64Path`, `TASS64`, the PATH, `%LOCALAPPDATA%\Programs\64tass`. Missing Java or 64tass: a message with a link (Adoptium, SourceForge) and a button for the setting.
- The library's sources: `prog8c -libdump` once per compiler into the extension's global storage, passed as `libraryFolder`.
- Language: contributes `prog8` (`.p8`) with a language configuration and a small grammar, so breakpoints work without another extension. The one existing Prog8 extension, `sadlogic.prog8-lang`, uses the same id, so they sit together.
- Commands, X16 Screen tab and the X16 Prog8 Live view as in the Oscar64 extension; the live view shows the subroutine and block variables.
- Tests: `npm test` (18: arguments, the dump, messages, the project, the template). DAP test `TheExtensionsBuildAndProjectDebugTheSample` runs the extension's own compile pipeline from `out/launch.js` with the real compiler, writes the project and debugs `samples/hello`, the debug mode making the listing itself.
- `npx @vscode/vsce package` gives a 250 KB `.vsix` with the debug mode in `debugmode/`.

From BitMagic.X16Oscar64's extension. `bitmagic-x16prog8`, depends on `yazwh0.bitmagic`.
- `prog8` debug type: `program` (a `.p8` to compile, or a `.prg` with its build output), `compile`, `compilerArgs`, `outputFolder` (default `build`), `project`, `stopOnEntry`, `run`, `onProgramEnd`, `renderOnStop`, `romFile`, `sourceFolder`. Compiles with `-target cx16 -noopt -asmlist -out <folder>` (an optimisation argument in `compilerArgs` drops `-noopt`), writes the X16D project and starts a `bmasm` configuration, as `launch.ts` does in the other two.
- Finding tools: settings for `prog8c` (a jar or a launcher script), `java` and `64tass`, else PATH; offer to download the pinned jar (Java and 64tass are the user's to install; say how).
- Compiler messages in the Problems view (format from Phase 0) and a problem matcher for tasks.
- Commands: Debug / Run Prog8 File on the X16, Compile with Prog8, Show the X16 Screen, Create X16 Prog8 Project; the X16 Screen tab and the live view.
- Breakpoints allowed in `prog8` files (and whatever language id the popular Prog8 extension uses, if there is one).
- `npm test` for launch configuration, arguments and message parsing; a DAP test that runs the extension's `buildProject` on the sample.

### Phase 5: packaging and release

**Done here** (2026-12-01):
- NuGet packages `BitMagic.X16Prog8` and `BitMagic.X16Prog8.Debugger` (BitMagic.X16Debugger is `PrivateAssets`); the mode also builds against the BitMagic NuGet packages (0.1.92). DAP test `TheDebugModeLoadsFromItsNuGetPackage` (`daptests.sh` packs first). The DAP client's package cache is now per client: it was static, and parallel tests overwrote each other's (Oscar64's copy has the same race).
- `.github/workflows/workflow.yml`, from Oscar64's, plus Java (setup-java, Temurin 21) and 64tass built from SVN at a pinned revision (r3243, 1.60) with MSVC, since SourceForge refuses scripted downloads. Not run yet: it needs the GitHub repo.
- The icon: the butterfly with "Prog8" (`vscode/scripts/make-icon.ps1`).
- Docs in `docs/Prog8` (landing, Debugging, Settings) to the docs' `STYLE.md`, with what to copy where in `docs/README.md`.

**Left for the user**: create the GitHub repo (and see the workflow run); trusted publishing policies on nuget.org, the Marketplace and Open VSX naming this repo and `workflow.yml`; the `NUGET_USER` secret; move the docs into BitMagic.Documentation; try the extension in a real VS Code window.

Same as BitMagic.X16Oscar64: NuGet packages `BitMagic.X16Prog8` and `BitMagic.X16Prog8.Debugger`, `workflow.yml` (Windows runner, ROM for snapshots, Java and 64tass set up for the TestData tool, trusted publishing to NuGet, the Marketplace and Open VSX on a `v*` tag), the butterfly icon with "Prog8", docs pages in `docs/Prog8` to BitMagic.Documentation's `STYLE.md`.

Left for the user: the GitHub repo, trusted publishing policies, the `NUGET_USER` secret, moving the docs into BitMagic.Documentation.

## Decisions to make along the way

- **Which Prog8 version to pin**: decided in Phase 0: 12.3.5.
- **Where types come from**: decided in Phase 0: `-dumpvars` for variables, the `.asm` for consts, array lengths and struct layouts, the source's `struct` declarations only for field types the asm can't tell apart. Longer term, a debug info file in Prog8 itself (line table, symbols with types and addresses, as JSON) would remove the guesswork from both; worth proposing upstream once we know exactly what's missing, but the debugger must not wait for it.
- **Default optimisation for debugging**: `-noopt` in the extension, unless Phase 0 shows the optimised line map is good enough.
- **Repo and package names**: `BitMagic.X16Prog8` for the repo and packages, extension "BitMagic X16 Prog8" (`bitmagic-x16prog8`), unless the user prefers otherwise.

## Risks

- The line comments, listing, label file and dump formats are undocumented and can change between releases; pin a version, keep readers tolerant, and test against the pin.
- The optimiser inlines, removes unused variables and turns `jsr`+`rts` into `jmp`, so lines and frames can go missing; recommend `-noopt` and say when a subroutine was inlined.
- Types from parsing the source could drift from what the compiler did (eg split arrays chosen by the compiler); cross-check against variable sizes in the listing.
- Prog8 is moving fast (structs and pointers are new, 14.0 is in beta); expect follow-up work per release.
- Java and 64tass make the toolchain heavier for users and CI than Oscar64's single binary.

## Working with the user

- UK English, concise, no em or en dashes in prose.
- Never commit or push in BitMagic without an explicit instruction. Ask before running downloaded tools.
