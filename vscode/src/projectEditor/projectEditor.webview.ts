// The project file's settings page. Built from the schema the extension sends, so new debugger settings
// show up once the schema is regenerated. Every change goes to the extension, which edits the document
// and sends the new contents back; the page is then redrawn from those. Vendored from BitMagic's editor.

import {
    JsonPath, Schema, displayName, findKey, formatAddress, getAt, isPlainObject, itemSchema,
    parseAddressText, parseNumber, parseNumberList, valueTypes
} from "./projectEditor.schema";

const vscode = acquireVsCodeApi();

/** BitMagic's order, for a schema that doesn't give one (x-categoryOrder). */
const DefaultCategoryOrder = ["Program", "Startup", "Compile", "SD Card", "Display and Audio", "Hardware", "ROM and Symbols", "Debugging"];
const OtherCategory = "Other";

interface Document {
    schema?: Schema;
    value: unknown;
    error?: string;
    fileName: string;
    title: string;
}

interface ViewState {
    search: string;
    modifiedOnly: boolean;
    open: string[]; // list items that are expanded, by path; they start folded
}

let doc: Document = { value: {}, fileName: "project.json", title: "Project Settings" };
const view: ViewState = { search: "", modifiedOnly: false, open: [], ...(vscode.getState() as Partial<ViewState> | undefined) };

let datalistId = 0;

window.addEventListener("message", event => {
    const message = event.data;
    if (message.command === "update") {
        doc = { schema: message.schema, value: message.value, error: message.error, fileName: message.fileName, title: message.title ?? "Project Settings" };
        render();
    }
});

vscode.postMessage({ command: "ready" });

// ---- messages to the extension

function set(path: JsonPath, value: unknown) {
    vscode.postMessage({ command: "set", path, value });
}

function reset(path: JsonPath) {
    vscode.postMessage({ command: "set", path });
}

function saveState() {
    vscode.setState(view);
}

// ---- small DOM helpers

type Child = Node | string | null | undefined | false;

function el<K extends keyof HTMLElementTagNameMap>(tag: K, props: Record<string, string> = {}, ...children: Child[]): HTMLElementTagNameMap[K] {
    const element = document.createElement(tag);
    for (const [k, v] of Object.entries(props)) {
        if (k === "class")
            element.className = v;
        else
            element.setAttribute(k, v);
    }
    for (const child of children) {
        if (child === null || child === undefined || child === false)
            continue;
        element.append(child);
    }
    return element;
}

function iconButton(icon: string, title: string, onClick: () => void): HTMLButtonElement {
    const button = el("button", { class: "icon-button", title, "aria-label": title }, el("span", { class: `codicon codicon-${icon}` }));
    button.addEventListener("click", e => {
        e.preventDefault();
        e.stopPropagation();
        onClick();
    });
    return button;
}

function textButton(text: string, icon: string | undefined, onClick: () => void, secondary = true): HTMLButtonElement {
    const button = el("button", { class: secondary ? "text-button secondary" : "text-button" },
        icon ? el("span", { class: `codicon codicon-${icon}` }) : null, text);
    button.addEventListener("click", e => {
        e.preventDefault();
        onClick();
    });
    return button;
}

const keyOf = (path: JsonPath, role = "") => JSON.stringify(path) + role;

// ---- rendering

function render() {
    const app = document.getElementById("app")!;

    // keep focus, what's being typed and the scroll position over the redraw
    const active = document.activeElement as HTMLInputElement | HTMLTextAreaElement | null;
    const activeKey = active?.dataset?.key;
    const typing = active && "value" in active && active.dataset.original !== undefined && active.value !== active.dataset.original ? active.value : undefined;
    const selection = active && "selectionStart" in active ? [active.selectionStart, active.selectionEnd] : undefined;
    const scroll = document.querySelector(".content")?.scrollTop ?? 0;

    app.replaceChildren(renderHeader(), doc.error ? renderError(doc.error) : renderBody());

    const content = document.querySelector(".content");
    if (content)
        content.scrollTop = scroll;

    if (activeKey) {
        const again = Array.from(app.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>("[data-key]")).find(e => e.dataset.key === activeKey);
        if (again) {
            if (typing !== undefined)
                again.value = typing;
            again.focus();
            if (selection && "setSelectionRange" in again && again.type !== "checkbox") {
                try { again.setSelectionRange(selection[0], selection[1]); } catch { /* not a text input */ }
            }
        }
    }

    applyFilter();
}

function renderHeader(): HTMLElement {
    const search = el("input", { class: "search", type: "search", placeholder: "Search settings", "aria-label": "Search settings", "data-key": "search" });
    search.value = view.search;
    search.addEventListener("input", () => {
        view.search = search.value;
        saveState();
        applyFilter();
    });

    const modified = el("input", { type: "checkbox", id: "modified-only", "data-key": "modified-only" });
    modified.checked = view.modifiedOnly;
    modified.addEventListener("change", () => {
        view.modifiedOnly = modified.checked;
        saveState();
        applyFilter();
    });

    return el("div", { class: "header" },
        el("div", { class: "title" },
            el("h1", {}, doc.title),
            el("span", { class: "file-name" }, doc.fileName),
            el("span", { class: "spacer" }),
            textButton("Open JSON", "json", () => vscode.postMessage({ command: "openJson" }))),
        el("div", { class: "toolbar" },
            search,
            el("label", { class: "modified-only", for: "modified-only" }, modified, "Only show settings in the file")));
}

function renderError(error: string): HTMLElement {
    return el("div", { class: "error-banner" },
        el("span", { class: "codicon codicon-error" }),
        el("div", {},
            el("p", {}, el("strong", {}, `${doc.fileName} can't be read: `), error),
            el("p", {}, "Fix it in the JSON editor. The settings page won't change the file until it can be read.")),
        textButton("Open JSON", "json", () => vscode.postMessage({ command: "openJson" }), false));
}

function renderBody(): HTMLElement {
    const schema = doc.schema!;
    const value = isPlainObject(doc.value) ? doc.value : {};
    const properties = schema.properties ?? {};

    // group by category, in the schema's order (or BitMagic's), anything else at the end
    const groups = new Map<string, TopSetting[]>();
    for (const setting of topSettings(schema, [], undefined)) {
        if (!groups.has(setting.category))
            groups.set(setting.category, []);
        groups.get(setting.category)!.push(setting);
    }
    const categoryOrder = schema["x-categoryOrder"] ?? DefaultCategoryOrder;
    const order = (category: string) => {
        const i = categoryOrder.indexOf(category);
        return i < 0 ? categoryOrder.length : i;
    };
    const categories = [...groups.keys()].sort((a, b) => order(a) - order(b));

    const toc = el("nav", { class: "toc" });
    const content = el("div", { class: "content" });

    for (const category of categories) {
        const section = el("section", { class: "category", "data-category": category }, el("h2", {}, category));
        for (const top of groups.get(category)!) {
            const setting = renderSetting(top.name, top.schema, top.path, getAt(value, top.path), true, top.required);
            if (setting)
                section.append(setting);
        }
        content.append(section);

        const link = el("a", { href: "#", "data-category": category }, category);
        link.addEventListener("click", e => {
            e.preventDefault();
            section.scrollIntoView({ block: "start" });
        });
        toc.append(link);
    }

    // keys in the file the schema doesn't know (case ignored, as the debugger reads them)
    const unknown = Object.keys(value).filter(k => findKey(properties, k) === undefined);
    if (unknown.length > 0) {
        content.append(el("section", { class: "category unknown", "data-category": "unknown" },
            el("h2", {}, "Not recognised"),
            el("p", { class: "description" }, "These are in the file but this version of the extension doesn't know them. They're left as they are; edit them in the JSON."),
            el("ul", {}, ...unknown.map(k => el("li", {}, el("code", {}, k))))));
    }

    return el("div", { class: "layout" }, toc, content);
}

interface TopSetting {
    name: string;
    schema: Schema;
    path: JsonPath;
    category: string;
    required: boolean;
}

/** The settings shown at the top of the page: the root's, with those of x-flatten sections in their place. */
function topSettings(schema: Schema, path: JsonPath, category: string | undefined): TopSetting[] {
    const result: TopSetting[] = [];
    for (const [name, s] of Object.entries(schema.properties ?? {})) {
        const own = s["x-category"] ?? category ?? OtherCategory;
        if (s["x-flatten"] && s.properties)
            result.push(...topSettings(s, [...path, name], own));
        else
            result.push({ name, schema: s, path: [...path, name], category: own, required: schema.required?.includes(name) ?? false });
    }
    return result;
}

type Kind = "boolean" | "enum" | "text" | "number" | "list" | "scalarList" | "section" | "json";

function kindOf(schema: Schema): Kind {
    if (schema.enum)
        return "enum";

    const t = valueTypes(schema);
    if (t.includes("array"))
        return schema.items?.oneOf || valueTypes(schema.items ?? {}).includes("object") ? "list" : "scalarList";
    if (t.includes("object"))
        return schema.properties ? "section" : "json";
    if (t.length === 1 && t[0] === "boolean")
        return "boolean";
    if (t.includes("string"))
        return "text"; // includes "string or number" (romSource address), kept as typed
    if (t.includes("integer") || t.includes("number"))
        return "number";
    return "json";
}

/** One setting: its name, description, control, and a reset button if it's in the file. */
function renderSetting(name: string, schema: Schema, path: JsonPath, value: unknown, root = false, required = false): HTMLElement | null {
    const present = value !== undefined;

    if (schema.deprecated && !present)
        return null;

    const kind = kindOf(schema);
    const setting = el("div", { class: `setting kind-${kind}` + (present ? " modified" : "") + (root ? " root" : "") });

    const header = el("div", { class: "setting-header" },
        el("span", { class: "setting-name" }, displayName(name), required ? el("span", { class: "required", title: "Required" }, " *") : null),
        el("code", { class: "setting-key", title: `Name in ${doc.fileName}: ${path.filter(i => typeof i === "string").join(".")}` }, name));

    if (present && !required) {
        const what = kind === "section" ? "Remove the section" : kind === "list" || kind === "scalarList" ? "Remove the list" : "Reset to the default";
        header.append(iconButton("discard", `${what} (takes it out of ${doc.fileName})`, () => reset(path)));
    }

    setting.append(header);

    if (schema.deprecated)
        setting.append(el("div", { class: "deprecated" }, el("span", { class: "codicon codicon-warning" }), " ", schema.deprecationMessage ?? "No longer used."));

    if (kind !== "boolean" && schema.description)
        setting.append(el("div", { class: "description" }, schema.description));

    switch (kind) {
        case "boolean": setting.append(renderCheckbox(schema, path, value)); break;
        case "enum": setting.append(renderEnum(schema, path, value)); break;
        case "text": setting.append(renderText(schema, path, value)); break;
        case "number": setting.append(renderNumber(schema, path, value)); break;
        case "scalarList": setting.append(renderScalarList(schema, path, value)); break;
        case "list": setting.append(renderList(schema, path, value)); break;
        case "section": setting.append(renderSection(schema, path, value)); break;
        case "json": setting.append(renderJson(path, value)); break;
    }

    return setting;
}

function renderCheckbox(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const id = "cb" + (datalistId++);
    const input = el("input", { type: "checkbox", id, "data-key": keyOf(path) });
    input.checked = value === undefined ? schema.default === true : value === true;
    input.addEventListener("change", () => set(path, input.checked));

    return el("label", { class: "checkbox", for: id }, input, el("span", { class: "description" }, schema.description ?? ""));
}

function renderEnum(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const select = el("select", { "data-key": keyOf(path) });
    const current = value === undefined ? schema.default : value;

    const values = [...schema.enum!];
    if (current !== undefined && !values.some(v => v === current))
        values.unshift(current); // something the schema doesn't list, keep it showing

    for (const v of values) {
        const option = el("option", { value: String(v) }, String(v) + (v === schema.default ? " (default)" : ""));
        select.append(option);
    }
    select.selectedIndex = Math.max(0, values.findIndex(v => v === current));
    select.addEventListener("change", () => set(path, values[select.selectedIndex]));
    return select;
}

function placeholderFor(schema: Schema): string {
    const d = schema.default;
    if (d === undefined || d === null || d === "")
        return "";
    if (typeof d === "number" && schema["x-editor"] === "address")
        return `Default: ${formatAddress(d)}`;
    return `Default: ${typeof d === "string" ? d : JSON.stringify(d)}`;
}

function textInput(schema: Schema, path: JsonPath, shown: string): HTMLInputElement {
    const input = el("input", { type: "text", "data-key": keyOf(path), spellcheck: "false" });
    input.value = shown;
    input.dataset.original = shown;
    const placeholder = placeholderFor(schema);
    if (placeholder)
        input.placeholder = placeholder;
    return input;
}

/** Adds a browse button for file and folder settings, and suggestions for ones with examples. */
function withExtras(schema: Schema, path: JsonPath, input: HTMLInputElement): HTMLElement {
    const row = el("div", { class: "input-row" }, input);

    if (schema.examples) {
        const id = "dl" + (datalistId++);
        input.setAttribute("list", id);
        row.append(el("datalist", { id }, ...schema.examples.map(e => el("option", { value: String(e) }))));
    }

    const editor = schema["x-editor"];
    if (editor === "file" || editor === "folder") {
        row.append(iconButton(editor === "file" ? "file" : "folder-opened", editor === "file" ? "Choose a file" : "Choose a folder",
            () => vscode.postMessage({ command: "browse", path, kind: editor, filters: schema["x-fileFilter"] ?? [] })));
    }

    return row;
}

function renderText(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    if (schema["x-editor"] === "address")
        return renderAddressText(schema, path, value);

    const input = textInput(schema, path, value === undefined || value === null ? "" : String(value));
    input.addEventListener("change", () => set(path, input.value === "" ? undefined : input.value));
    return withExtras(schema, path, input);
}

/** Addresses the file holds as text (or text or a number): typed like any number, written how the debugger reads them. */
function renderAddressText(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const shown = typeof value === "number" ? formatAddress(value) : value === undefined || value === null ? "" : String(value);
    const input = textInput(schema, path, shown);
    if (!input.placeholder)
        input.placeholder = "eg $c000 or 0xc000";
    const error = el("div", { class: "input-error", hidden: "" });

    input.addEventListener("change", () => {
        const result = parseAddressText(input.value, schema);
        input.classList.toggle("invalid", result.error !== undefined);
        error.textContent = result.error ?? "";
        error.hidden = result.error === undefined;
        if (result.error === undefined)
            set(path, result.value);
    });

    return el("div", {}, withExtras(schema, path, input), error);
}

function renderNumber(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const address = schema["x-editor"] === "address";
    const integer = valueTypes(schema).includes("integer");
    const shown = typeof value === "number" ? (address ? formatAddress(value) : String(value)) : value === undefined || value === null ? "" : String(value);

    const input = textInput(schema, path, shown);
    const error = el("div", { class: "input-error", hidden: "" });

    input.addEventListener("change", () => {
        if (input.value.trim() === "") {
            set(path, undefined);
            return;
        }

        const n = parseNumber(input.value, integer);
        let problem = n === undefined ? (integer ? "Enter a whole number, eg 10, $0a or 0x0a." : "Enter a number.") : undefined;
        if (n !== undefined && schema.minimum !== undefined && n < schema.minimum)
            problem = `The smallest it can be is ${schema.minimum}.`;
        if (n !== undefined && schema.maximum !== undefined && n > schema.maximum)
            problem = `The largest it can be is ${schema.maximum}.`;

        input.classList.toggle("invalid", problem !== undefined);
        error.textContent = problem ?? "";
        error.hidden = problem === undefined;

        if (problem === undefined)
            set(path, n);
    });

    return el("div", {}, withExtras(schema, path, input), error);
}

/** Lists of strings are one per line, lists of numbers are separated by commas or spaces. */
function renderScalarList(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const items = schema.items ?? {};
    const numbers = valueTypes(items).some(t => t === "integer" || t === "number");
    const list = Array.isArray(value) ? value : undefined;
    const defaults = Array.isArray(schema.default) ? schema.default : [];
    const error = el("div", { class: "input-error", hidden: "" });

    if (numbers) {
        const input = textInput({}, path, list ? list.join(", ") : "");
        input.placeholder = defaults.length > 0 ? `Default: ${defaults.join(", ")}` : "eg 13, $0d, 0x0d";
        input.addEventListener("change", () => {
            if (input.value.trim() === "") {
                set(path, undefined);
                return;
            }
            const parsed = parseNumberList(input.value);
            let problem = parsed === undefined ? "Enter numbers separated by commas or spaces, eg 13, $0d, 0x0d." : undefined;
            if (parsed && items.minimum !== undefined && parsed.some(n => n < items.minimum!))
                problem = `Each number must be at least ${items.minimum}.`;
            if (parsed && items.maximum !== undefined && parsed.some(n => n > items.maximum!))
                problem = `Each number must be at most ${items.maximum}.`;

            input.classList.toggle("invalid", problem !== undefined);
            error.textContent = problem ?? "";
            error.hidden = problem === undefined;
            if (problem === undefined)
                set(path, parsed);
        });
        return el("div", {}, input, error);
    }

    const textarea = el("textarea", { "data-key": keyOf(path), spellcheck: "false" });
    textarea.value = list ? list.map(String).join("\n") : "";
    textarea.dataset.original = textarea.value;
    textarea.rows = Math.min(16, Math.max(3, (list ?? defaults).length + 1));
    textarea.placeholder = defaults.length > 0 ? "Default:\n" + defaults.join("\n") : "One per line";
    textarea.addEventListener("change", () => {
        const lines = textarea.value.split(/\r?\n/).map(i => i.trim()).filter(i => i.length > 0);
        set(path, lines.length === 0 ? undefined : lines);
    });

    const hint = items["x-editor"] === "file" ? el("div", { class: "hint" }, "One file per line.") : el("div", { class: "hint" }, "One per line.");
    return el("div", {}, textarea, hint);
}

function renderSection(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const section = el("div", { class: "section" });
    for (const [name, s] of Object.entries(schema.properties ?? {})) {
        const setting = renderSetting(name, s, [...path, name], getAt(value, [name]), false, schema.required?.includes(name) ?? false);
        if (setting)
            section.append(setting);
    }
    return section;
}

/** Free-form JSON, for settings the schema doesn't describe (eg a debug mode's own settings). */
function renderJson(path: JsonPath, value: unknown): HTMLElement {
    const textarea = el("textarea", { class: "json", "data-key": keyOf(path), spellcheck: "false" });
    textarea.value = value === undefined ? "" : JSON.stringify(value, null, 2);
    textarea.dataset.original = textarea.value;
    textarea.rows = Math.min(16, Math.max(3, textarea.value.split("\n").length + 1));
    textarea.placeholder = "JSON, eg { \"name\": \"value\" }";
    const error = el("div", { class: "input-error", hidden: "" });

    textarea.addEventListener("change", () => {
        if (textarea.value.trim() === "") {
            set(path, undefined);
            return;
        }
        try {
            const parsed = JSON.parse(textarea.value);
            textarea.classList.remove("invalid");
            error.hidden = true;
            set(path, parsed);
        }
        catch (e) {
            textarea.classList.add("invalid");
            error.textContent = `Not valid JSON: ${(e as Error).message}`;
            error.hidden = false;
        }
    });
    return el("div", {}, textarea, error);
}

/** A list of entries, each a card with its own settings. */
function renderList(schema: Schema, path: JsonPath, value: unknown): HTMLElement {
    const list = Array.isArray(value) ? value : [];
    const container = el("div", { class: "list" });

    list.forEach((item, index) => container.append(renderItem(schema, path, list, item, index)));

    const add = el("div", { class: "list-add" });
    const kinds = schema.items?.oneOf;
    if (kinds) {
        for (const k of kinds) {
            const type = k.properties?.type?.const;
            add.append(textButton(`Add ${k.title ?? type}`, "add", () => addItem(path, { type }, list.length)));
        }
    }
    else {
        add.append(textButton("Add", "add", () => addItem(path, {}, list.length)));
    }
    container.append(add);

    return container;
}

/** Items are folded by where they are in the list, so that follows them when they move. */
function remapOpen(path: JsonPath, map: (index: number) => number | undefined) {
    const prefix = JSON.stringify(path).slice(0, -1) + ",";
    view.open = view.open.flatMap(key => {
        if (!key.startsWith(prefix))
            return [key];
        const rest = key.slice(prefix.length);
        const match = rest.match(/^(\d+)\]$/);
        if (!match)
            return [key];
        const to = map(Number(match[1]));
        return to === undefined ? [] : [keyOf([...path, to])];
    });
    saveState();
}

function addItem(path: JsonPath, item: unknown, length: number) {
    view.open.push(keyOf([...path, length]));
    saveState();
    vscode.postMessage({ command: "addItem", path, item });
}

function moveItem(path: JsonPath, index: number, direction: number) {
    const to = index + direction;
    remapOpen(path, i => i === index ? to : i === to ? index : i);
    vscode.postMessage({ command: "moveItem", path, index, direction });
}

function removeItem(path: JsonPath, index: number, length: number) {
    remapOpen(path, i => i === index ? undefined : i > index ? i - 1 : i);
    vscode.postMessage({ command: "removeItem", path, index });
}

function itemTitle(item: unknown, schema: Schema | undefined, index: number): string {
    const kind = schema?.title ? `${schema.title}: ` : "";
    if (isPlainObject(item)) {
        const label = Object.entries(item).find(([k, v]) => k.toLowerCase() !== "type" && typeof v === "string" && v.length > 0)?.[1];
        if (typeof label === "string")
            return kind + label;
    }
    return `${kind}Item ${index + 1}`;
}

function renderItem(listSchema: Schema, path: JsonPath, list: unknown[], item: unknown, index: number): HTMLElement {
    const itemPath = [...path, index];
    const key = keyOf(itemPath);
    const schema = itemSchema(listSchema, item);

    const details = el("details", { class: "item" });
    details.open = view.open.includes(key);
    details.addEventListener("toggle", () => {
        view.open = view.open.filter(i => i !== key);
        if (details.open)
            view.open.push(key);
        saveState();
    });

    const buttons = el("span", { class: "item-buttons" });
    if (index > 0)
        buttons.append(iconButton("arrow-up", "Move up", () => moveItem(path, index, -1)));
    if (index < list.length - 1)
        buttons.append(iconButton("arrow-down", "Move down", () => moveItem(path, index, 1)));
    buttons.append(iconButton("trash", "Remove", () => removeItem(path, index, list.length)));

    details.append(el("summary", {}, el("span", { class: "item-title" }, itemTitle(item, schema, index)), buttons));

    if (!schema) {
        const type = getAt(item, ["type"]);
        details.append(el("p", { class: "description" },
            typeof type === "string" ? `Unknown type '${type}'. Edit this entry in the JSON.` : "This entry has no 'type'. Edit it in the JSON."));
        return details;
    }

    const body = el("div", { class: "item-body" });
    if (schema.description)
        body.append(el("div", { class: "description" }, schema.description));

    for (const [name, s] of Object.entries(schema.properties ?? {})) {
        if (s.const !== undefined)
            continue; // the 'type' that picked this kind of entry
        const setting = renderSetting(name, s, [...itemPath, name], getAt(item, [name]), false, schema.required?.includes(name) ?? false);
        if (setting)
            body.append(setting);
    }
    details.append(body);
    return details;
}

// ---- search and the 'only in the file' filter

function applyFilter() {
    const words = view.search.toLowerCase().split(/\s+/).filter(i => i.length > 0);

    for (const category of Array.from(document.querySelectorAll<HTMLElement>("section.category"))) {
        let visible = 0;
        for (const setting of Array.from(category.querySelectorAll<HTMLElement>(".setting.root"))) {
            const text = (setting.textContent ?? "").toLowerCase() + " " + inputValues(setting);
            const show = (!view.modifiedOnly || setting.classList.contains("modified")) && words.every(w => text.includes(w));
            setting.hidden = !show;
            if (show)
                visible++;
        }

        const isUnknown = category.classList.contains("unknown");
        category.hidden = !isUnknown && visible === 0;

        const link = document.querySelector<HTMLElement>(`nav.toc a[data-category="${CSS.escape(category.dataset.category ?? "")}"]`);
        if (link)
            link.hidden = category.hidden;
    }

    const content = document.querySelector(".content");
    if (content) {
        content.querySelector(".no-results")?.remove();
        if (Array.from(content.querySelectorAll<HTMLElement>("section.category")).every(i => i.hidden))
            content.append(el("p", { class: "no-results" }, view.modifiedOnly && words.length === 0 ? "Nothing is set in the file, everything is at its default." : "No settings match."));
    }
}

function inputValues(element: HTMLElement): string {
    return Array.from(element.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>("input[type=text], textarea")).map(i => i.value.toLowerCase()).join(" ");
}
