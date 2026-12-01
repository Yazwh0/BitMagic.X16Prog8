// Copies built files into the extension. An X16D from the last Run Extension window can still have them open for a
// few seconds (it loads the debug mode straight from the file), so a locked file is retried before giving up.
const fs = require('fs');
const path = require('path');

const sleep = ms => Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);

function copyWithRetry(from, to, seconds = 15) {
    for (let waited = 0; ; waited++) {
        try {
            fs.copyFileSync(from, to);
            return;
        } catch (e) {
            if (!['EPERM', 'EBUSY', 'EACCES'].includes(e.code) || waited >= seconds)
                throw new Error(`Couldn't copy ${path.basename(to)}: ${e.code}. Something still has it open, probably X16D from a ` +
                    `Run Extension window (with bitMagic.debugger.useLspProcessForDebugging it lasts as long as the window). Close that window and try again.`);
            if (waited === 0)
                console.log(`${path.basename(to)} is in use, waiting for it...`);
            sleep(1000);
        }
    }
}

/** Copies the files in from whose names match pattern into to, which is created if need be. */
module.exports = function copyFiles(from, to, pattern, missing) {
    if (!fs.existsSync(from) || !fs.readdirSync(from).some(f => pattern.test(f))) {
        console.error(missing);
        process.exit(1);
    }

    fs.mkdirSync(to, { recursive: true });
    for (const file of fs.readdirSync(from).filter(f => pattern.test(f))) {
        copyWithRetry(path.join(from, file), path.join(to, file));
        console.log(`${path.basename(to)}/${file}`);
    }
};
