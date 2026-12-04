import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const editor = await readFile('LiveDeskEngine/Views/EditorView.cs', 'utf8');
const renderer = await readFile('LiveDeskEngine/Wallpapers/editor/scene.js', 'utf8');
const declaration = editor.match(/private static readonly string\[\] Types = \[(.*?)\];/s);
assert.ok(declaration, 'Editor effect type list is missing');
const types = [...declaration[1].matchAll(/"([A-Za-z]+)"/g)].map(match => match[1]);
assert.equal(types.length, 53, 'Editor must expose 53 layer, widget and effect types');
assert.equal(new Set(types).size, types.length, 'Editor type names must be unique');

const extended = renderer.match(/const EXTENDED_EFFECTS = new Set\(\[(.*?)\]\);/s);
assert.ok(extended, 'Extended effect renderer registry is missing');
const rendered = [...extended[1].matchAll(/"([A-Za-z]+)"/g)].map(match => match[1]);
for (const name of rendered) assert.ok(types.includes(name), `Renderer effect ${name} is not available in editor`);
const builtIn = new Set(['Text', 'Clock', 'Date', 'Calendar', 'Countdown', 'Image', 'Video', 'GLSL', 'Particles', 'Snow', 'Rain', 'Fog', 'Water', 'Aurora', 'Stars', 'Fireflies', 'Galaxy']);
for (const name of types.filter(name => !builtIn.has(name))) assert.ok(rendered.includes(name), `Editor effect ${name} has no renderer`);
assert.ok(types.includes('Date') && types.includes('Calendar'), 'Date and calendar widgets must be available');
assert.match(renderer, /Calendar: 'div'/, 'Calendar widget must render as a DOM layer');
assert.match(renderer, /function calendarText\(date\)/, 'Calendar widget must generate a localized month grid');
 assert.match(renderer, /c\.kind === 'Date'/, 'Date widget must render a localized date');
assert.match(renderer, /c\.kind === 'Countdown'/, 'Countdown widget must render a remaining time');
assert.match(editor, /SelectedDateChanged/, 'Countdown target date must be configurable in the editor');
console.log(`PASS: ${types.length} editor types; ${rendered.length} additional animated effects are registered.`);
