import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const load = name => JSON.parse(readFileSync(new URL(`../src/locales/${name}.json`, import.meta.url), 'utf8'));
const variables = text => [...text.matchAll(/\{(\w+)\}/g)].map(match => match[1]).sort();
const en = load('en');
const fr = load('fr');

test('French has exactly the English keys', () => {
    assert.deepEqual(Object.keys(fr).sort(), Object.keys(en).sort());
});

test('French uses the same variables', () => {
    for (const key of Object.keys(en)) {
        assert.deepEqual(variables(fr[key] ?? ''), variables(en[key]), key);
    }
});
