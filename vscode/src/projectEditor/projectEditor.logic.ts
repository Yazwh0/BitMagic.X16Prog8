// Changes to project.json text for the settings editor. Edits go through jsonc-parser so comments,
// formatting and settings the editor doesn't know about are kept. Settings that are set back to their
// default are taken out of the file rather than written.

import * as jsonc from "jsonc-parser";
import { JsonPath, Schema, deepEqual, findKey, getAt, isDefault, isPlainObject, schemaAt } from "./projectEditor.schema";

export interface ParsedProject {
    value: unknown;
    /** Set if the text isn't valid JSON, in which case the editor doesn't change it. */
    error?: string;
}

const ParseOptions: jsonc.ParseOptions = { allowTrailingComma: true, disallowComments: false };

export function parseProject(text: string): ParsedProject {
    if (text.trim().length === 0)
        return { value: {} };

    const errors: jsonc.ParseError[] = [];
    const value = jsonc.parse(text, errors, ParseOptions);

    if (errors.length > 0) {
        const e = errors[0];
        const line = text.slice(0, e.offset).split("\n").length;
        return { value, error: `${jsonc.printParseErrorCode(e.error)} on line ${line}.` };
    }

    if (!isPlainObject(value))
        return { value, error: "The file should hold a JSON object." };

    return { value };
}

/** The path with each key spelt as it is in the file, as the debugger matches keys ignoring case. */
export function actualPath(value: unknown, path: JsonPath): JsonPath {
    const result: JsonPath = [];
    let current = value;
    for (const segment of path) {
        if (typeof segment === "string" && isPlainObject(current)) {
            const key = findKey(current, segment) ?? segment;
            result.push(key);
            current = current[key];
        }
        else {
            result.push(segment);
            current = Array.isArray(current) && typeof segment === "number" ? current[segment] : undefined;
        }
    }
    return result;
}

/** Indents new text the way the file already is. */
export function formattingFor(text: string): jsonc.FormattingOptions {
    const eol = text.includes("\r\n") ? "\r\n" : "\n";
    const indent = text.match(/^([ \t]+)\S/m)?.[1];

    if (indent?.startsWith("\t"))
        return { insertSpaces: false, tabSize: 4, eol };

    return { insertSpaces: true, tabSize: indent ? indent.length : 4, eol };
}

function edit(text: string, path: JsonPath, value: unknown, isArrayInsertion = false): string {
    if (text.trim().length === 0)
        text = "{}";

    const edits = jsonc.modify(text, path, value, { formattingOptions: formattingFor(text), isArrayInsertion });
    return jsonc.applyEdits(text, edits);
}

function exists(text: string, path: JsonPath): boolean {
    const tree = jsonc.parseTree(text, undefined, ParseOptions);
    return tree !== undefined && jsonc.findNodeAtLocation(tree, path) !== undefined;
}

function remove(text: string, path: JsonPath): string {
    return exists(text, path) ? edit(text, path, undefined) : text;
}

/**
 * Takes out sections left empty, eg compileOptions once its last setting goes back to the default.
 * Stops at list items, as removing those would remove the item.
 */
function removeEmptySections(text: string, path: JsonPath): string {
    for (let i = path.length - 1; i > 0; i--) {
        const sectionPath = path.slice(0, i);
        if (typeof sectionPath[sectionPath.length - 1] === "number")
            break;

        const section = getAt(parseProject(text).value, sectionPath);
        if (!isPlainObject(section) || Object.keys(section).length > 0)
            break;

        text = remove(text, actualPath(parseProject(text).value, sectionPath));
    }
    return text;
}

/**
 * Sets the setting at the path (schema names, any case in the file). Undefined, or the default value,
 * takes it out of the file.
 */
export function setValue(text: string, schema: Schema, path: JsonPath, value: unknown): string {
    const current = parseProject(text).value;
    const settingSchema = schemaAt(schema, current, path);
    const p = actualPath(current, path);

    if (value === undefined || (settingSchema && isDefault(value, settingSchema)))
        return removeEmptySections(remove(text, p), path);

    if (deepEqual(getAt(current, path), value))
        return text;

    return edit(text, p, value);
}

/** Adds an item to the end of a list, creating the list if it isn't in the file. */
export function addItem(text: string, path: JsonPath, item: unknown): string {
    const current = parseProject(text).value;
    const list = getAt(current, path);
    const p = actualPath(current, path);

    if (!Array.isArray(list))
        return edit(text, p, [item]);

    return edit(text, [...p, list.length], item, true);
}

/** Removes an item from a list. The list goes too if that leaves it as its default (empty). */
export function removeItem(text: string, schema: Schema, path: JsonPath, index: number): string {
    const current = parseProject(text).value;
    const list = getAt(current, path);
    if (!Array.isArray(list) || index < 0 || index >= list.length)
        return text;

    const rest = list.filter((_, i) => i !== index);
    const listSchema = schemaAt(schema, current, path);
    if (listSchema && isDefault(rest, listSchema))
        return removeEmptySections(remove(text, actualPath(current, path)), path);

    return edit(text, [...actualPath(current, path), index], undefined);
}

/** Moves a list item up (-1) or down (+1). */
export function moveItem(text: string, path: JsonPath, index: number, direction: number): string {
    const current = parseProject(text).value;
    const list = getAt(current, path);
    const to = index + direction;
    if (!Array.isArray(list) || index < 0 || index >= list.length || to < 0 || to >= list.length)
        return text;

    // swap the two in place, which keeps the list's formatting
    const p = actualPath(current, path);
    text = edit(text, [...p, index], list[to]);
    return edit(text, [...p, to], list[index]);
}

export interface TextChange {
    offset: number;
    length: number;
    text: string;
}

/** One replacement that turns the old text into the new, so undo and the cursor stay sensible. */
export function minimalChange(oldText: string, newText: string): TextChange | undefined {
    if (oldText === newText)
        return undefined;

    let start = 0;
    const max = Math.min(oldText.length, newText.length);
    while (start < max && oldText[start] === newText[start])
        start++;

    let end = 0;
    while (end < max - start && oldText[oldText.length - 1 - end] === newText[newText.length - 1 - end])
        end++;

    return { offset: start, length: oldText.length - start - end, text: newText.slice(start, newText.length - end) };
}
