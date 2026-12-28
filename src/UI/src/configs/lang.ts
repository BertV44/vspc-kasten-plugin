import en from '../locales/en.json';

export type PluginLang = typeof en;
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
