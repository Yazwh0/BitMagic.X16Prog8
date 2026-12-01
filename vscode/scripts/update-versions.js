// Fills in the choices for the bitMagicX16Prog8.prog8Version setting (the Settings page shows them as a dropdown)
// from Prog8's GitHub releases, keeping the ones the debugger supports. Run after compiling (it uses out/tools.js);
// CI runs it before packaging, so each release of the extension lists the Prog8 releases out at the time.
// If GitHub can't be reached the list already in package.json is kept.
//   node scripts/update-versions.js
const fs = require('fs');
const https = require('https');
const path = require('path');
const { parseReleases, supportedReleases, prog8Version } = require('../out/tools');

const packagePath = path.join(__dirname, '..', 'package.json');

function get(url) {
    return new Promise((resolve, reject) => {
        const headers = { 'User-Agent': 'bitmagic-x16prog8-build', Accept: 'application/vnd.github+json' };
        if (process.env.GITHUB_TOKEN)
            headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`;
        https.get(url, { headers }, response => {
            if (response.statusCode !== 200) {
                response.resume();
                reject(new Error(`HTTP ${response.statusCode}`));
                return;
            }
            let text = '';
            response.setEncoding('utf8');
            response.on('data', c => text += c);
            response.on('end', () => resolve(text));
        }).on('error', reject);
    });
}

async function main() {
    let releases;
    try {
        releases = supportedReleases(parseReleases(JSON.parse(await get('https://api.github.com/repos/irmen/prog8/releases?per_page=100'))));
    } catch (e) {
        console.warn(`Couldn't get Prog8's releases (${e.message}), so the Prog8 version list is left as it is.`);
        return;
    }
    if (releases.length === 0) {
        console.warn('No supported Prog8 releases found, so the Prog8 version list is left as it is.');
        return;
    }

    const latest = releases.find(r => !r.prerelease)?.version;
    const values = ['', 'latest', 'latest-beta'];
    const labels = [`Tested (${prog8Version})`, 'Latest release', 'Latest, including betas'];
    const descriptions = [
        `The version the debugger is made and tested with, ${prog8Version}.`,
        `The newest release, whatever it is when you build${latest ? ` (${latest} when this extension was made)` : ''}.`,
        `The newest release including betas (${releases[0].version} when this extension was made).`,
    ];
    for (const r of releases) {
        values.push(r.version);
        const notes = [r.prerelease ? 'beta' : '', r.version === prog8Version ? 'tested' : ''].filter(n => n);
        labels.push(notes.length ? `${r.version} (${notes.join(', ')})` : r.version);
        descriptions.push(`Prog8 ${r.version}${r.prerelease ? ', a beta' : ''}, released ${r.published.slice(0, 10)}.`);
    }

    // the Settings page can't take a typed value in a dropdown, so this points at the text setting below it
    values.push('other');
    labels.push('Other (type it in below)');
    descriptions.push('The version typed in Prog8 Version Other, eg a release newer than this extension.');

    const text = fs.readFileSync(packagePath, 'utf8');
    const pkg = JSON.parse(text);
    const setting = pkg.contributes.configuration.properties['bitMagicX16Prog8.prog8Version'];
    setting.enum = values;
    setting.enumItemLabels = labels;
    setting.enumDescriptions = descriptions;
    delete setting.examples;
    const updated = JSON.stringify(pkg, null, 4) + '\n';
    if (updated !== text) {
        fs.writeFileSync(packagePath, updated);
        console.log(`Prog8 versions: ${values.slice(3, -1).join(', ')}`);
    } else {
        console.log('Prog8 versions already up to date.');
    }
}

main().catch(e => {
    console.error(e);
    process.exit(1);
});
