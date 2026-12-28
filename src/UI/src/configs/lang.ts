import type { AssertLangTexts, BaseLang } from '@veeam-vspc/shared/vspc/interfaces';

import type en from '../locales/en/other.json';

export type Locale = 'en' | 'fr';

/** First supported language of navigator.languages, English otherwise. */
export const resolveLocale = (languages: readonly string[]): Locale => {
    for (const language of languages) {
        const primary = language.toLowerCase().split('-')[0];
        if (primary === 'en' || primary === 'fr') {
            return primary;
        }
    }
    return 'en';
};

// Fails the type check when the English file lacks a key that the shared components read.
export type PluginLang = AssertLangTexts<typeof en> & BaseLang;
