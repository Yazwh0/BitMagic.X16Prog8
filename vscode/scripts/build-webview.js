// Bundles the settings page's script for the webview, and copies its stylesheet and the codicons font next to it,
// into out/projectEditor.
const esbuild = require('esbuild');
const fs = require('fs');
const path = require('path');

const root = path.join(__dirname, '..');
const out = path.join(root, 'out', 'projectEditor');
fs.mkdirSync(out, { recursive: true });

esbuild.buildSync({
    entryPoints: [path.join(root, 'src', 'projectEditor', 'projectEditor.webview.ts')],
    outfile: path.join(out, 'projectEditor.webview.js'),
    bundle: true,
    format: 'esm',
    target: 'es2020',
    sourcemap: true,
    logLevel: 'warning',
});

for (const file of [
    path.join(root, 'src', 'projectEditor', 'projectEditor.css'),
    path.join(root, 'node_modules', '@vscode', 'codicons', 'dist', 'codicon.css'),
    path.join(root, 'node_modules', '@vscode', 'codicons', 'dist', 'codicon.ttf'),
])
    fs.copyFileSync(file, path.join(out, path.basename(file)));
