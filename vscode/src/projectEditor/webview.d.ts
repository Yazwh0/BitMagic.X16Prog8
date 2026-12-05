// VS Code gives the webview acquireVsCodeApi() when it runs. No imports or exports, so this stays global.

declare function acquireVsCodeApi(): {
    postMessage(message: unknown): void;
    getState(): unknown;
    setState(state: unknown): void;
};
