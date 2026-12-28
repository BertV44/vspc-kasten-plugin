import { readFileSync } from 'node:fs';
import { describe, expect, test } from 'vitest';

import { resolveLocale } from '../src/configs/lang';

const load = (name: string): Record<string, string> =>
    JSON.parse(readFileSync(new URL(`../src/locales/${name}/other.json`, import.meta.url), 'utf8'));
const variables = (text: string) => [...text.matchAll(/\{(\w+)\}/g)].map(match => match[1]).sort();
const en = load('en');
const fr = load('fr');

describe('locales', () => {
    test('French has exactly the English keys', () => {
        expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
    });

    test('French uses the same variables', () => {
        for (const key of Object.keys(en)) {
            expect(variables(fr[key] ?? ''), key).toEqual(variables(en[key]));
        }
    });

    test('no em dash', () => {
        for (const text of [...Object.values(en), ...Object.values(fr)]) {
            expect(text).not.toContain('\u2014');
        }
    });
});

describe('resolveLocale', () => {
    test('picks the first supported browser language', () => {
        expect(resolveLocale(['de-DE', 'fr-CA', 'en'])).toBe('fr');
        expect(resolveLocale(['en-US', 'fr'])).toBe('en');
    });

    test('falls back to English', () => {
        expect(resolveLocale(['de', 'es'])).toBe('en');
        expect(resolveLocale([])).toBe('en');
    });
});
