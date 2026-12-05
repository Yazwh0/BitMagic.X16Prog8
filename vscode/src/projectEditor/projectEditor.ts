// The settings page for a project file, built from its schema. Vendored from BitMagic's project.json editor
// (BitMagic.VSC/src/projectEditor) and made independent of it, as the start of a package any of the X16
// extensions can use: registerProjectEditor with the file, schema and names.
import * as vscode from "vscode";
import * as fs from "fs";
import * as path from "path";
import { addItem, minimalChange, moveItem, parseProject, removeItem, setValue } from "./projectEditor.logic";
import { JsonPath, Schema, getAt } from "./projectEditor.schema";

export interface ProjectEditorOptions {
    /** The custom editor's view type, as in package.json's customEditors. */
    viewType: string;
    /** The project file's name, eg prog8.bitmagic.json. */
    fileName: string;
    /** The schema, relative to the extension. */
    schema: string;
    /** The page's heading. */
    title: string;
    /** Commands to register: open the page (for a file, or the workspace's), and open the file as JSON. */
    openSettingsCommand: string;
    openJsonCommand: string;
    /** Called when the settings command finds no project file; can create one and return it. */
    createProject?: () => Promise<vscode.Uri | undefined>;
}

// Messages from the webview
type WebviewMessage =
    | { command: "ready" }
    | { command: "set", path: JsonPath, value?: unknown }
    | { command: "addItem", path: JsonPath, item: unknown }
    | { command: "removeItem", path: JsonPath, index: number }
    | { command: "moveItem", path: JsonPath, index: number, direction: number }
    | { command: "browse", path: JsonPath, kind: "file" | "folder", filters: string[] }
    | { command: "openJson" };

/** Registers the settings page, its commands, and a link at the top of the file when it's open as JSON. */
export function registerProjectEditor(context: vscode.ExtensionContext, options: ProjectEditorOptions): vscode.Disposable {
    const provider = new ProjectEditorProvider(context, options);
    const pattern = `**/${options.fileName}`;

    return vscode.Disposable.from(
        vscode.window.registerCustomEditorProvider(options.viewType, provider, {
            webviewOptions: { retainContextWhenHidden: true }
        }),
        vscode.commands.registerCommand(options.openSettingsCommand, async (uri?: vscode.Uri) => {
            const target = uri instanceof vscode.Uri ? uri : await provider.findProject();
            if (target)
                await vscode.commands.executeCommand("vscode.openWith", target, options.viewType);
        }),
        vscode.commands.registerCommand(options.openJsonCommand, async (uri?: vscode.Uri) => {
            const target = uri instanceof vscode.Uri ? uri : activeUri();
            if (target)
                await vscode.commands.executeCommand("vscode.openWith", target, "default");
        }),
        vscode.languages.registerCodeLensProvider({ scheme: "file", pattern }, {
            provideCodeLenses: document => [
                new vscode.CodeLens(new vscode.Range(0, 0, 0, 0), {
                    title: "$(settings-gear) Open Project Settings",
                    tooltip: "Edit this file with the settings page",
                    command: options.openSettingsCommand,
                    arguments: [document.uri]
                })
            ]
        }),
    );
}

function activeUri(): vscode.Uri | undefined {
    const input = vscode.window.tabGroups.activeTabGroup.activeTab?.input;
    if (input instanceof vscode.TabInputText || input instanceof vscode.TabInputCustom)
        return input.uri;
    return vscode.window.activeTextEditor?.document.uri;
}

/**
 * A settings page for the project file, built from its schema. It edits the text document, so undo, saving and
 * source control work as they do in the text editor, which can be open alongside.
 */
class ProjectEditorProvider implements vscode.CustomTextEditorProvider {

    private _schema: Schema | undefined;

    constructor(private readonly _context: vscode.ExtensionContext, private readonly _options: ProjectEditorOptions) { }

    /** The open project file, or one in the workspace, asking which if there's more than one, or offering to create one. */
    async findProject(): Promise<vscode.Uri | undefined> {
        const name = this._options.fileName.toLowerCase();
        const active = activeUri();
        if (active && path.basename(active.fsPath).toLowerCase() === name)
            return active;

        const found = await vscode.workspace.findFiles(`**/${this._options.fileName}`, "**/{node_modules,bin,obj,build}/**", 50);
        if (found.length === 0) {
            if (this._options.createProject)
                return this._options.createProject();
            vscode.window.showInformationMessage(`There's no ${this._options.fileName} in the workspace.`);
            return undefined;
        }

        if (found.length === 1)
            return found[0];

        const picked = await vscode.window.showQuickPick(
            found.map(uri => ({ label: vscode.workspace.asRelativePath(uri), uri })).sort((a, b) => a.label.localeCompare(b.label)),
            { placeHolder: "Which project?" });
        return picked?.uri;
    }

    private _loadSchema(): Schema {
        if (!this._schema) {
            const file = vscode.Uri.joinPath(this._context.extensionUri, this._options.schema).fsPath;
            this._schema = JSON.parse(fs.readFileSync(file, "utf8")) as Schema;
        }
        return this._schema;
    }

    public resolveCustomTextEditor(document: vscode.TextDocument, panel: vscode.WebviewPanel): void {
        const webview = panel.webview;
        webview.options = { enableScripts: true };
        webview.html = this._getWebviewContent(webview);

        const schema = this._loadSchema();

        const update = () => {
            const parsed = parseProject(document.getText());
            webview.postMessage({
                command: "update",
                schema,
                value: parsed.value,
                error: parsed.error,
                fileName: path.basename(document.uri.fsPath),
                title: this._options.title,
            });
        };

        const changes = vscode.workspace.onDidChangeTextDocument(e => {
            if (e.document.uri.toString() === document.uri.toString() && e.contentChanges.length > 0)
                update();
        });
        panel.onDidDispose(() => changes.dispose());

        webview.onDidReceiveMessage(async (message: WebviewMessage) => {
            switch (message.command) {
                case "ready":
                    update();
                    return;
                case "set":
                    await this._change(document, text => setValue(text, schema, message.path, message.value));
                    return;
                case "addItem":
                    await this._change(document, text => addItem(text, message.path, message.item));
                    return;
                case "removeItem":
                    await this._change(document, text => removeItem(text, schema, message.path, message.index));
                    return;
                case "moveItem":
                    await this._change(document, text => moveItem(text, message.path, message.index, message.direction));
                    return;
                case "browse":
                    await this._browse(document, schema, message.path, message.kind, message.filters);
                    return;
                case "openJson":
                    await vscode.commands.executeCommand("vscode.openWith", document.uri, "default", vscode.ViewColumn.Beside);
                    return;
            }
        });
    }

    private async _change(document: vscode.TextDocument, change: (text: string) => string) {
        const text = document.getText();
        if (parseProject(text).error)
            return; // never write over a file that doesn't parse

        const edit = minimalChange(text, change(text));
        if (!edit)
            return;

        const workspaceEdit = new vscode.WorkspaceEdit();
        workspaceEdit.replace(document.uri, new vscode.Range(document.positionAt(edit.offset), document.positionAt(edit.offset + edit.length)), edit.text);
        await vscode.workspace.applyEdit(workspaceEdit);
    }

    /**
     * Paths are relative to the project's base folder: its basePath (from the file's folder) if it's set, otherwise
     * the file's own folder. Ones on another drive stay absolute.
     */
    private _baseFolder(document: vscode.TextDocument): string {
        const own = path.dirname(document.uri.fsPath);
        const basePath = getAt(parseProject(document.getText()).value, ["basePath"]);

        if (typeof basePath === "string" && basePath.trim().length > 0)
            return path.resolve(own, basePath);

        return own;
    }

    private async _browse(document: vscode.TextDocument, schema: Schema, settingPath: JsonPath, kind: "file" | "folder", filters: string[]) {
        const baseFolder = this._baseFolder(document);
        const current = getAt(parseProject(document.getText()).value, settingPath);
        const start = typeof current === "string" && current.length > 0 && !current.includes("*")
            ? path.resolve(baseFolder, current)
            : baseFolder;

        const result = await vscode.window.showOpenDialog({
            canSelectFiles: kind === "file",
            canSelectFolders: kind === "folder",
            canSelectMany: false,
            defaultUri: vscode.Uri.file(fs.existsSync(start) ? start : baseFolder),
            filters: kind === "file" && filters.length > 0
                ? { "Suggested": filters, "All files": ["*"] }
                : undefined,
        });

        if (!result || result.length === 0)
            return;

        const chosen = result[0].fsPath;
        let relative = path.relative(baseFolder, chosen);
        if (path.isAbsolute(relative))
            relative = chosen; // another drive
        relative = relative.length === 0 ? "." : relative.split(path.sep).join("/");

        await this._change(document, text => setValue(text, schema, settingPath, relative));
    }

    private _getWebviewContent(webview: vscode.Webview) {
        const uri = (...p: string[]) => webview.asWebviewUri(vscode.Uri.joinPath(this._context.extensionUri, ...p));
        const nonce = getNonce();

        return /*html*/ `<!DOCTYPE html>
        <html lang="en">
            <head>
                <meta charset="UTF-8">
                <meta name="viewport" content="width=device-width, initial-scale=1.0">
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; font-src ${webview.cspSource}; style-src ${webview.cspSource}; script-src 'nonce-${nonce}';">
                <title>${this._options.title}</title>
                <link rel="stylesheet" href="${uri("out", "projectEditor", "codicon.css")}">
                <link rel="stylesheet" href="${uri("out", "projectEditor", "projectEditor.css")}">
            </head>
            <body>
                <div id="app"></div>
                <script type="module" nonce="${nonce}" src="${uri("out", "projectEditor", "projectEditor.webview.js")}"></script>
            </body>
        </html>`;
    }
}

function getNonce() {
    const possible = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    let text = "";
    for (let i = 0; i < 32; i++)
        text += possible.charAt(Math.floor(Math.random() * possible.length));
    return text;
}
