// Helpers for reading a project file's schema. Used by both the extension and the settings page webview,
// so no vscode or node imports here. Vendored from BitMagic's editor (BitMagic.VSC/src/projectEditor),
// with the x-flatten and x-categoryOrder hints added.

export interface Schema {
    title?: string;
    description?: string;
    type?: string | string[];
    default?: unknown;
    enum?: unknown[];
    examples?: unknown[];
    const?: unknown;
    minimum?: number;
    maximum?: number;
    properties?: Record<string, Schema>;
    required?: string[];
    items?: Schema;
    oneOf?: Schema[];
    deprecated?: boolean;
    deprecationMessage?: string;
    "x-category"?: string;
    "x-editor"?: "file" | "folder" | "address";
    "x-fileFilter"?: string[];
    /** On a section: its settings are shown as if they were at the top, each in its own category (the section's if it has none). */
    "x-flatten"?: boolean;
    /** On the root: the order of the categories on the page. Others come after. */
    "x-categoryOrder"?: string[];
}

export type JsonPath = (string | number)[];

export function types(schema: Schema): string[] {
    if (schema.type === undefined)
        return [];
    return Array.isArray(schema.type) ? schema.type : [schema.type];
}

export function hasType(schema: Schema, type: string): boolean {
    return types(schema).includes(type);
}

/** The schema's types, without null. */
export function valueTypes(schema: Schema): string[] {
    return types(schema).filter(i => i !== "null");
}

export function isPlainObject(value: unknown): value is Record<string, unknown> {
    return typeof value === "object" && value !== null && !Array.isArray(value);
}

export function deepEqual(a: unknown, b: unknown): boolean {
    if (a === b)
        return true;

    if (Array.isArray(a) && Array.isArray(b))
        return a.length === b.length && a.every((v, i) => deepEqual(v, b[i]));

    if (isPlainObject(a) && isPlainObject(b)) {
        const keys = Object.keys(a);
        return keys.length === Object.keys(b).length && keys.every(k => k in b && deepEqual(a[k], b[k]));
    }

    return false;
}

/**
 * True if the value is what the debugger would use anyway, so it doesn't need to be in the file.
 * Settings without a default (eg romBank) only have null as their default.
 */
export function isDefault(value: unknown, schema: Schema): boolean {
    if (value === undefined)
        return true;

    if (!("default" in schema))
        return value === null;

    return deepEqual(value, schema.default);
}

/** The key in the object matching the name, ignoring case, as the debugger reads project files. */
export function findKey(obj: Record<string, unknown>, name: string): string | undefined {
    if (name in obj)
        return name;

    const lower = name.toLowerCase();
    return Object.keys(obj).find(k => k.toLowerCase() === lower);
}

/** The value at the path, matching keys ignoring case. */
export function getAt(value: unknown, path: JsonPath): unknown {
    let current = value;
    for (const segment of path) {
        if (typeof segment === "number") {
            if (!Array.isArray(current))
                return undefined;
            current = current[segment];
        }
        else {
            if (!isPlainObject(current))
                return undefined;
            const key = findKey(current, segment);
            current = key === undefined ? undefined : current[key];
        }
    }
    return current;
}

/** The schema for an item in a list. Lists with different kinds of item (eg 'files') pick one by its 'type'. */
export function itemSchema(listSchema: Schema, item: unknown): Schema | undefined {
    const items = listSchema.items;
    if (!items?.oneOf)
        return items;

    const type = isPlainObject(item) ? getAt(item, ["type"]) : undefined;
    if (typeof type !== "string")
        return undefined;

    return items.oneOf.find(i => typeof i.properties?.type?.const === "string" && i.properties.type.const.toLowerCase() === type.toLowerCase());
}

/** The schema for the setting at the path. The document's value is needed to pick the kind of list item. */
export function schemaAt(root: Schema, value: unknown, path: JsonPath): Schema | undefined {
    let schema: Schema | undefined = root;
    for (let i = 0; i < path.length && schema; i++) {
        const segment = path[i];
        if (typeof segment === "number")
            schema = itemSchema(schema, getAt(value, path.slice(0, i + 1)));
        else
            schema = schema.properties?.[segment];
    }
    return schema;
}

const Words: Record<string, string> = {
    sd: "SD", rom: "ROM", ram: "RAM", rtc: "RTC", nv: "NV", fx: "FX", nmi: "NMI", dbg: "Debug", cc65: "cc65",
};

/** "sdCardFinalOutput" -> "SD Card Final Output" */
export function displayName(name: string): string {
    const words = name
        .replace(/([a-z0-9])([A-Z])/g, "$1 $2")
        .split(/\s+/)
        .filter(i => i.length > 0)
        .map(i => Words[i.toLowerCase()] ?? i.charAt(0).toUpperCase() + i.slice(1));

    return words.join(" ");
}

/** Reads a number as typed: decimal, $c000, 0xc000 or %1010. Undefined if it isn't one. */
export function parseNumber(text: string, integer: boolean): number | undefined {
    const t = text.trim().replace(/_/g, "");
    if (t.length === 0)
        return undefined;

    const negative = t.startsWith("-");
    const body = negative ? t.slice(1) : t;

    let value: number;
    if (/^\$[0-9a-f]+$/i.test(body))
        value = parseInt(body.slice(1), 16);
    else if (/^0x[0-9a-f]+$/i.test(body))
        value = parseInt(body.slice(2), 16);
    else if (/^%[01]+$/.test(body))
        value = parseInt(body.slice(1), 2);
    else if (integer ? /^\d+$/.test(body) : /^(\d+\.?\d*|\.\d+)(e[+-]?\d+)?$/i.test(body))
        value = Number(body);
    else
        return undefined;

    return negative ? -value : value;
}

/** Reads a list of numbers separated by commas, spaces or new lines. Undefined if any isn't a number. */
export function parseNumberList(text: string): number[] | undefined {
    const parts = text.split(/[\s,]+/).filter(i => i.length > 0);
    const values = parts.map(i => parseNumber(i, true));
    return values.some(i => i === undefined) ? undefined : values as number[];
}

/** $c000 style, for addresses. Negative numbers (eg -1 for 'not set') stay as they are. */
export function formatAddress(value: number): string {
    if (value < 0)
        return value.toString();
    return "$" + value.toString(16).toUpperCase().padStart(4, "0");
}

/**
 * An address typed into a field the file holds as text. Numbers can be typed like any other ($febd,
 * 0xfebd, decimal, or bare hex with a letter in it, eg febd). Fields that are only text (jump table
 * ranges, which the debugger reads as hex) are written as 0xFEBD; ones that also take a number
 * (romSource address) get the number, and anything else is kept as typed, as an expression.
 */
export function parseAddressText(text: string, schema: Schema): { value?: unknown, error?: string } {
    const t = text.trim();
    if (t.length === 0)
        return { value: undefined };

    const n = parseNumber(t, true) ?? (/^[0-9a-f]*[a-f][0-9a-f]*$/i.test(t) ? parseInt(t, 16) : undefined);

    if (valueTypes(schema).includes("integer"))
        return { value: n ?? t };

    if (n === undefined || n < 0)
        return { error: "Enter an address, eg $febd, 0xfebd or 65213." };

    return { value: "0x" + n.toString(16).toUpperCase().padStart(4, "0") };
}
