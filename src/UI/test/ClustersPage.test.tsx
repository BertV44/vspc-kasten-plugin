// @vitest-environment jsdom
import React from 'react';
import { cleanup, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { renderInShell } from './render';

const api = { getOverview: vi.fn(), refresh: vi.fn(), remove: vi.fn(), getClusters: vi.fn(), getDetail: vi.fn() };

// A stable t, as react-i18next gives (a new one on every render would rerun every effect that uses it).
// Built in vi.hoisted: importing ./render from the factory would deadlock, since the UI kit imports react-i18next.
const translation = vi.hoisted(() => {
    const texts = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;
    return { t: (selector: (lang: Record<string, string>) => string) => selector(texts) };
});
vi.mock('react-i18next', () => ({ useTranslation: () => translation }));
vi.mock('../src/api', async () => ({ ...(await vi.importActual<typeof import('../src/api')>('../src/api')), useKastenApi: () => api }));

const { ClustersPage, columns } = await import('../src/views/ClustersPage');

describe('ClustersPage', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        localStorage.clear();
        api.getOverview.mockResolvedValue([
            {
                id: 'c1',
                name: 'prod-paris',
                endpoint: 'https://api.prod-paris.example:6443',
                token: { state: 'Valid', expiresAt: '2027-03-24T09:12:00Z', fromClaim: true },
                health: { state: 'Critical', reasons: ['ActionsFailed'] },
                checkedAt: '2026-12-29T10:05:00Z',
                k10Version: '9.0.13',
                policyCount: 14,
                pausedPolicyCount: 1,
                failedActions: 3,
                completedActions: 212,
            },
        ]);
    });

    afterEach(cleanup);

    // jsdom has no layout, so the grid draws no rows: the page is proved by what it asks and shows around them.
    it('reads the overview, and lets the portal tell a failed load', async () => {
        renderInShell(<ClustersPage />);
        await waitFor(() => expect(api.getOverview).toHaveBeenCalled());
        expect(api.getOverview).toHaveBeenCalledWith(true);
    });

    it('labels the plugin as a community plugin', () => {
        const view = renderInShell(<ClustersPage />);
        expect(view.getByText('COMMUNITY_NOTICE')).toBeInTheDocument();
    });

    it('gives the Portal Administrator the add, edit and remove actions', async () => {
        const view = renderInShell(<ClustersPage />);
        await waitFor(() => expect(api.getOverview).toHaveBeenCalled());
        for (const action of ['ADD', 'EDIT', 'REMOVE', 'DETAILS', 'REFRESH']) {
            expect(view.queryAllByText(action).length, action).toBeGreaterThan(0);
        }
    });

    it('gives the Portal Operator details and refresh only', async () => {
        const view = renderInShell(<ClustersPage />, { administrator: false });
        await waitFor(() => expect(api.getOverview).toHaveBeenCalled());
        for (const action of ['ADD', 'EDIT', 'REMOVE']) {
            expect(view.queryAllByText(action), action).toHaveLength(0);
        }
        for (const action of ['DETAILS', 'REFRESH']) {
            expect(view.queryAllByText(action).length, action).toBeGreaterThan(0);
        }
    });

    it('shows the licensed nodes of a cluster against its limit, and nothing without a count', () => {
        const cell = columns(translation.t as never).find(column => column.id === 'nodeCount')!.cell as (row: unknown) => React.ReactNode;

        expect(cell({ nodeCount: 1, nodeLimit: 505 })).toBe('NODES_OF_LIMIT');
        expect(cell({ nodeCount: null })).toBeNull();
    });

    it('tells the licensed nodes in use over every cluster above the grid', async () => {
        const view = renderInShell(<ClustersPage />);
        await waitFor(() => expect(view.getByText('NODES_TOTAL')).toBeInTheDocument());
        // The one row has no node count.
        expect(view.getByText('NODES_MISSING')).toBeInTheDocument();
    });

    // The grid draws no rows in jsdom, so the cell of the column is rendered by itself.
    it('marks a last read that comes from the history', () => {
        const cell = columns(translation.t as never).find(column => column.id === 'checkedAt')!.cell as (row: unknown) => React.ReactElement;
        const row = { checkedAt: '2026-12-29T10:05:00Z' };

        const live = renderInShell(cell({ ...row, fromHistory: false }));
        expect(live.queryByText('FROM_HISTORY')).not.toBeInTheDocument();
        live.unmount();

        const recorded = renderInShell(cell({ ...row, fromHistory: true }));
        expect(recorded.getByText('FROM_HISTORY')).toBeInTheDocument();
    });

    it('has a Company column, hidden by default, that shows the name, the uid marked unknown, or nothing', () => {
        const company = columns(translation.t as never).find(column => column.id === 'company')!;
        expect(company.hidden).toBe(true);

        const cell = company.cell as (row: unknown) => React.ReactNode;
        expect(cell({ companyUid: 'co-1', companyName: 'Acme' })).toBe('Acme');
        expect(cell({ companyUid: 'co-2', companyUnknown: true })).toBe('COMPANY_UNKNOWN');
        expect(cell({ companyUid: 'co-3' })).toBe('co-3');
        expect(cell({})).toBe('');
    });
});
