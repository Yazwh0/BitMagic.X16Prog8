import * as vscode from 'vscode';

/** A BitMagic session started by this extension (the bmasm configuration is marked x16prog8). */
export function isProg8Session(session: vscode.DebugSession | undefined): session is vscode.DebugSession {
    return !!session && session.type === 'bmasm' && session.configuration.x16prog8 === true;
}

/** VS Code only has a stack frame or thread of a session focused while it's stopped. */
export function isPaused(session: vscode.DebugSession): boolean {
    const item = vscode.debug.activeStackItem;
    return !!item && item.session.id === session.id;
}
