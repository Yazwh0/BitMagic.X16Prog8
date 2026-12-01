// What F5 (Run Extension) does first: builds the debug mode, copies it into the extension, and compiles the
// TypeScript, so the window that opens has everything as it is in the source.
//
// The debug mode needs MSBuild when it builds against a ../BitMagic checkout (BitMagic's emulator core is C++),
// found with vswhere; against the NuGet packages dotnet would do, but MSBuild works for both.
const { execFileSync } = require('child_process');
const fs = require('fs');
const path = require('path');

const root = path.join(__dirname, '..', '..');
const run = (exe, args) => execFileSync(exe, args, { cwd: root, stdio: 'inherit' });

function msbuild() {
    const vswhere = path.join(process.env['ProgramFiles(x86)'] || 'C:\\Program Files (x86)', 'Microsoft Visual Studio', 'Installer', 'vswhere.exe');
    if (process.platform === 'win32' && fs.existsSync(vswhere)) {
        const found = execFileSync(vswhere, ['-latest', '-prerelease', '-requires', 'Microsoft.Component.MSBuild', '-find', 'MSBuild\\**\\Bin\\amd64\\MSBuild.exe'], { encoding: 'utf8' })
            .split(/\r?\n/).find(l => l.trim());
        if (found)
            return found.trim();
    }
    return undefined;
}

const project = path.join('src', 'BitMagic.X16Prog8.Debugger', 'BitMagic.X16Prog8.Debugger.csproj');
const ms = msbuild();
if (ms)
    run(ms, [project, '-restore', '-p:Configuration=Debug', '-p:Platform=x64', '-v:m', '-nologo']);
else
    run('dotnet', ['build', project, '-c', 'Debug', '-p:Platform=x64', '-nologo', '-v', 'q']);

// the copy retries while an X16D from the last window still has the files open
const node = process.execPath;
run(node, [path.join(__dirname, 'copy-debugmode.js')]);

const tsc = path.join(__dirname, '..', 'node_modules', 'typescript', 'bin', 'tsc');
execFileSync(node, [tsc, '-p', path.join(__dirname, '..')], { stdio: 'inherit' });
