// @vitest-environment jsdom
import React from 'react';
import { cleanup, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import pageConfig from '../layout-config/page-config.json';
import summaryConfig from '../layout-config/summary-page-config.json';
import { SUMMARY_PAGE_PATH } from '../src/configs/paths';
import { renderInShell } from './render';

const api = { getOverview: vi.fn() };

// A stable t, as react-i18next gives. Built in vi.hoisted: importing ./render from the factory would deadlock.
const translation = vi.hoisted(() => {
    const texts = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;
    return { t: (selector: (lang: Record<string, string>) => string) => selector(texts) };
});
vi.mock('react-i18next', () => ({ useTranslation: () => translation }));
vi.mock('../src/api', async () => ({ ...(await vi.importActual<typeof import('../src/api')>('../src/api')), useKastenApi: () => api }));

const { KastenSummaryPage } = await import('../src/views/KastenSummaryPage');
const { roleConfig } = await import('../src/configs/roles');

const overviewRow = (id: string, state: string, nodeCount: number | null = null) => ({
    id,
    name: id,
    endpoint: `https://${id}.example:6443`,
    token: { state: 'Valid', fromClaim: true },
    health: { state, reasons: [] },
    fromHistory: false,
    nodeCount,
    nodeLimit: nodeCount == null ? null : 505,
});

describe('KastenSummaryPage', () => {
    beforeEach(() => {
        vi.clearAllMocks();
    });

    afterEach(cleanup);

    it('reads the overview and counts the clusters per health state, every state in the legend', async () => {
        api.getOverview.mockResolvedValue([overviewRow('a', 'Healthy'), overviewRow('b', 'Critical'), overviewRow('c', 'Critical'), overviewRow('d', 'Unknown')]);
        const view = renderInShell(<KastenSummaryPage />);

        await waitFor(() => expect(view.getAllByText('HEALTH_CRITICAL').length).toBeGreaterThan(0));
        expect(api.getOverview).toHaveBeenCalled();
        for (const state of ['HEALTH_HEALTHY', 'HEALTH_WARNING', 'HEALTH_CRITICAL', 'HEALTH_UNKNOWN']) {
            expect(view.getAllByText(state).length, state).toBeGreaterThan(0);
        }
        expect(view.getAllByText('KASTEN_SUMMARY').length).toBeGreaterThan(0);
    });

    it('adds the licensed nodes of every cluster, and says how many clusters have no count', async () => {
        api.getOverview.mockResolvedValue([overviewRow('a', 'Healthy', 3), overviewRow('b', 'Warning', 4), overviewRow('c', 'Unknown')]);
        const view = renderInShell(<KastenSummaryPage />);

        await waitFor(() => expect(view.getAllByText('LICENSE_CONSUMPTION').length).toBeGreaterThan(0));
        expect(view.getAllByText('NODES_IN_USE').length).toBeGreaterThan(0);
        expect(view.getAllByText('7').length).toBeGreaterThan(0);
        expect(view.getAllByText('NODES_MISSING').length).toBeGreaterThan(0);
    });

    it('puts the clusters to look at first, with their first reason, and the failed actions of the last 24 hours', async () => {
        api.getOverview.mockResolvedValue([
            { ...overviewRow('prod', 'Critical'), health: { state: 'Critical', reasons: ['ActionsFailed', 'ProfileInvalid'] }, failedActions: 3 },
            overviewRow('lab', 'Healthy'),
        ]);
        const view = renderInShell(<KastenSummaryPage />);

        await waitFor(() => expect(view.getByText('ATTENTION_TITLE')).toBeInTheDocument());
        expect(view.getByText('prod')).toBeInTheDocument();
        expect(view.queryByText('lab')).toBeNull();
        expect(view.getByText('REASON_AND_MORE')).toBeInTheDocument();
        expect(view.getByText('FAILED_ACTIONS_24H')).toBeInTheDocument();
        expect(view.getByText('3')).toBeInTheDocument();
    });

    it('says so when no cluster needs attention', async () => {
        api.getOverview.mockResolvedValue([overviewRow('lab', 'Healthy')]);
        const view = renderInShell(<KastenSummaryPage />);

        await waitFor(() => expect(view.getByText('ATTENTION_NONE')).toBeInTheDocument());
    });

    it('links to the plugin window, as a full page load out of the frame', async () => {
        api.getOverview.mockResolvedValue([overviewRow('a', 'Healthy')]);
        const view = renderInShell(<KastenSummaryPage />);

        const link = await waitFor(() => view.getByText('OPEN_CLUSTERS').closest('a')!);
        expect(link.getAttribute('href')).toMatch(/\/$/);
        expect(link.getAttribute('target')).toBe('_top');
    });

    it('says so when the overview does not load', async () => {
        api.getOverview.mockRejectedValue(new Error('offline'));
        const view = renderInShell(<KastenSummaryPage />);

        await waitFor(() => expect(view.getAllByText('LOAD_FAILED').length).toBeGreaterThan(0));
    });

    // The portal opens /plugins/{guid}/<pagePath> in its frame: every role of the Home entry needs a top-level route there.
    it('has a top-level route at the pagePath of its Home entry, for every role of the entry', () => {
        const entry = summaryConfig.internals.find(internal => internal.location.pagePath === SUMMARY_PAGE_PATH);

        expect(entry?.location.pathFromRoot).toEqual(['', 'home']);
        // A group of its own at the bottom of the Home menu, not in Monitoring.
        expect((entry as { groupId?: string }).groupId).toBe('KastenK10');
        expect(summaryConfig.title).toBe('Summary');
        expect(entry?.roles).toEqual(['PortalAdministrator', 'PortalOperator']);
        for (const role of entry!.roles) {
            const config = roleConfig(role as never);
            expect(config.routes.some(route => route.path === SUMMARY_PAGE_PATH && route.component === KastenSummaryPage), role).toBe(true);
        }
        // The plugin's own entry stays alone in its file.
        expect(pageConfig.internals.map(internal => internal.location.pathFromRoot[0])).toEqual(['plugins']);
    });
});
