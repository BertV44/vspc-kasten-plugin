import { loadPluginLocale } from '@veeam-vspc/shared/vspc/helpers';
import type { i18n as I18n } from 'i18next';
import resourcesToBackend from 'i18next-resources-to-backend';
import { initReactI18next } from 'react-i18next';

import { resolveLocale } from './lang';

export const defaultNS = 'other';

/**
 * Starts in the browser language. The core module then calls changeLanguage with the portal language,
 * read from the portal settings (not verified on a VSPC server).
 */
export const configureI18n = (i18n: I18n) => async () => {
    const lng = resolveLocale(navigator.languages);
    document.documentElement.lang = lng;
    await i18n
        .use(resourcesToBackend(loadPluginLocale))
        .use(initReactI18next)
        .init({
            lng,
            fallbackLng: 'en',
            defaultNS,
            ns: [defaultNS],
            interpolation: { escapeValue: false },
        });
    return i18n;
};
