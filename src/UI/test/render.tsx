import React from 'react';
import { render } from '@testing-library/react';
import { GlobalContext } from '@veeam-vspc/shared/components';
import { CompanyPrefixes, VeeamVspcProductPrefixes } from '@veeam-vspc/shared/vspc/enums';
import { AppStorage } from '@veeam-vspc/shared/vspc/helpers';
import { MemoryRouter } from 'react-router-dom';
import { vi } from 'vitest';

/** Texts as their own keys: a test reads which text a component chose, in any language. */
export const keys = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;

export const notificationService = { warning: vi.fn(), info: vi.fn(), confirm: vi.fn() };

/** Renders inside the shell's global context: texts, the user, the formats, the grid storage. */
export const renderInShell = (element: React.ReactElement, { administrator = true } = {}) => {
    const appDataStore = {
        formats: { netShortDate: 'dd.MM.yyyy', netShortTime: 'HH:mm' },
        portalUser: { isPortalAdministrator: () => administrator },
    };
    const appStorage = new AppStorage(CompanyPrefixes.VeeamVspc, 'KastenPlugin' as VeeamVspcProductPrefixes, 'test-user');
    const services = { configuratorService: undefined, notificationService };
    return render(
        <GlobalContext.Provider value={{ lang: keys, appDataStore, appStorage, services, addons: {} } as never}>
            <MemoryRouter>{element}</MemoryRouter>
        </GlobalContext.Provider>,
    );
};
