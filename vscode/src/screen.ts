// The X16's screen in a VS Code tab, with typing: X16D's getScreen request a number of times a second while
// the program runs (and once at each stop), and keys pressed in the tab sent with its keyboardInput request.
// From the BitMagic X16 BASIC extension.
import * as vscode from 'vscode';
import { isProg8Session, isPaused } from './sessions';
import { x16Key } from './keys';

const framesPerSecond = 20;
const pausedEvery = 10;     // while paused, a frame every this many ticks (2 a second), in case the screen changes anyway

export class ScreenPanel implements vscode.Disposable {
    private panel?: vscode.WebviewPanel;
    private timer?: NodeJS.Timeout;
    private ticks = 0;
    private busy = false;
    private lastError?: string;
    private keys: Promise<unknown> = Promise.resolve();   // key events go one after another, in order
    private readonly disposables: vscode.Disposable[] = [];

    constructor(private readonly output?: vscode.OutputChannel) {
        this.disposables.push(
            vscode.debug.registerDebugAdapterTrackerFactory('bmasm', { createDebugAdapterTracker: s => this.tracker(s) }),
            vscode.debug.onDidStartDebugSession(s => {
                if (isProg8Session(s) && vscode.workspace.getConfiguration('bitMagicX16Prog8').get<boolean>('openScreen', true))
                    this.show(true);
            }),
            vscode.debug.onDidChangeActiveDebugSession(() => this.refresh()),
            vscode.debug.onDidChangeActiveStackItem(() => this.refresh()),
            vscode.debug.onDidTerminateDebugSession(() => this.refresh()),
        );
    }

    private tracker(session: vscode.DebugSession): vscode.DebugAdapterTracker | undefined {
        if (!isProg8Session(session))
            return undefined;

        return {
            onWillReceiveMessage: (message: any) => {
                if (message.type === 'request' && ['continue', 'next', 'stepIn', 'stepOut', 'configurationDone'].includes(message.command))
                    this.refresh();
            },
            onDidSendMessage: (message: any) => {
                if (message.type === 'event' && ['stopped', 'continued'].includes(message.event))
                    this.refresh();
            },
        };
    }

    /** Opens the tab beside the code, or brings it forward. */
    show(preserveFocus = false) {
        if (this.panel) {
            this.panel.reveal(undefined, preserveFocus);
            return;
        }

        this.panel = vscode.window.createWebviewPanel('x16prog8.screen', 'X16 Screen',
            { viewColumn: vscode.ViewColumn.Beside, preserveFocus },
            { enableScripts: true, retainContextWhenHidden: true });
        this.panel.webview.html = this.html();
        this.panel.webview.onDidReceiveMessage(m => this.onMessage(m));
        this.panel.onDidChangeViewState(() => this.refresh());
        this.panel.onDidDispose(() => { this.panel = undefined; this.refresh(); });
        this.refresh();
    }

    /**
     * Polls while there's a session of ours and the tab can be seen: every tick while it runs, less often while
     * it's paused, so the screen can't get stuck if the state is ever wrong.
     */
    private refresh() {
        const session = vscode.debug.activeDebugSession;
        const ours = isProg8Session(session);
        vscode.commands.executeCommand('setContext', 'x16prog8.debugging', ours);

        const polling = !!this.panel?.visible && ours;
        if (polling && !this.timer)
            this.timer = setInterval(() => this.tick(), 1000 / framesPerSecond);
        else if (!polling && this.timer) {
            clearInterval(this.timer);
            this.timer = undefined;
        }

        if (!this.panel)
            return;

        const state = !ours ? 'none' : isPaused(session) ? 'paused' : 'running';
        this.panel.webview.postMessage({ type: 'state', state });
        if (ours)
            this.frame();
    }

    private tick() {
        const session = vscode.debug.activeDebugSession;
        if (isProg8Session(session) && (!isPaused(session) || ++this.ticks % pausedEvery === 0))
            this.frame();
    }

    private async frame() {
        const session = vscode.debug.activeDebugSession;
        if (!this.panel || !isProg8Session(session) || this.busy)
            return;

        this.busy = true;
        try {
            const response = await session.customRequest('getScreen', {});
            const png = response?.Display; // X16D's responses are PascalCase
            if (png)
                this.panel?.webview.postMessage({ type: 'frame', png });
            else
                this.log(`the screen request gave no image: ${JSON.stringify(response)?.slice(0, 200)}`);
        } catch (e: any) {
            this.log(`the screen request failed: ${e?.message ?? e}`); // eg the session is ending
        } finally {
            this.busy = false;
        }
    }

    /** To the output, once each until something different happens, so a failing poll doesn't flood it. */
    private log(message: string) {
        if (message === this.lastError)
            return;
        this.lastError = message;
        this.output?.appendLine(`X16 Screen: ${message}`);
    }

    private onMessage(message: any) {
        if (message?.type !== 'key')
            return;

        const session = vscode.debug.activeDebugSession;
        const key = x16Key(message.code);
        if (!isProg8Session(session) || !key)
            return;

        this.keys = this.keys
            .then(() => session.customRequest('keyboardInput', { key, down: !!message.down }))
            .catch(() => undefined);
    }

    private html(): string {
        const nonce = Math.random().toString(36).slice(2);
        return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'nonce-${nonce}';">
<style>
    html, body { height: 100%; margin: 0; }
    body { display: flex; flex-direction: column; background: var(--vscode-editor-background); color: var(--vscode-descriptionForeground);
        font-family: var(--vscode-font-family); font-size: var(--vscode-font-size); }
    #toolbar { display: flex; align-items: center; gap: 6px; padding: 6px 8px; border-bottom: 1px solid var(--vscode-panel-border, transparent); }
    #state { display: flex; align-items: center; gap: 6px; color: var(--vscode-foreground); }
    #dot { width: 9px; height: 9px; border-radius: 50%; background: var(--vscode-disabledForeground); }
    #state.running #dot { background: var(--vscode-debugIcon-startForeground, #89d185); }
    #state.paused #dot { background: var(--vscode-debugIcon-pauseForeground, #cca700); }
    #screen { flex: 1; min-height: 0; display: flex; align-items: center; justify-content: center; outline: none; padding: 8px; }
    #screen img { max-width: 100%; max-height: 100%; aspect-ratio: 4 / 3; image-rendering: pixelated; background: #000; }
    #screen:focus img { outline: 1px solid var(--vscode-focusBorder); }
    #status { padding: 2px 8px 6px; }
</style>
</head>
<body>
<div id="toolbar"><div id="state"><span id="dot"></span><span id="stateText">Not debugging</span></div></div>
<div id="screen" tabindex="0"><img id="image" alt="X16 screen"></div>
<div id="status">No program is being debugged.</div>
<script nonce="${nonce}">
    const vscode = acquireVsCodeApi();
    const screen = document.getElementById('screen');
    const image = document.getElementById('image');
    const status = document.getElementById('status');
    const stateBox = document.getElementById('state');
    const stateText = document.getElementById('stateText');
    const held = new Set();
    let state = 'none';

    const labels = { running: 'Running', paused: 'Paused', none: 'Not debugging' };

    function showStatus() {
        stateBox.className = state;
        stateText.textContent = labels[state];
        status.textContent = state === 'none' ? 'No program is being debugged.'
            : document.activeElement === screen ? 'Typing goes to the X16' : 'Click the screen to type';
    }

    function send(code, down) {
        if (down) held.add(code); else held.delete(code);
        vscode.postMessage({ type: 'key', code, down });
    }

    screen.addEventListener('keydown', e => {
        e.preventDefault();
        if (!e.repeat)  // the emulator repeats held keys itself
            send(e.code, true);
    });
    screen.addEventListener('keyup', e => { e.preventDefault(); send(e.code, false); });
    // let go of anything still held, or the X16 thinks it's still down
    screen.addEventListener('blur', () => { for (const code of [...held]) send(code, false); showStatus(); });
    screen.addEventListener('focus', showStatus);
    screen.addEventListener('mousedown', () => screen.focus());

    window.addEventListener('message', e => {
        const m = e.data;
        if (m.type === 'frame') {
            image.src = 'data:image/png;base64,' + m.png;
        } else if (m.type === 'state') {
            state = m.state;
            showStatus();
        }
    });
</script>
</body>
</html>`;
    }

    dispose() {
        if (this.timer)
            clearInterval(this.timer);
        this.panel?.dispose();
        this.disposables.forEach(d => d.dispose());
    }
}
