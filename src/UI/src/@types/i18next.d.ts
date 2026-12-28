import type other from '../locales/en/other.json';

declare module 'i18next' {
    interface CustomTypeOptions {
        defaultNS: 'other';
        resources: { other: typeof other };
        enableSelector: true;
    }
}
