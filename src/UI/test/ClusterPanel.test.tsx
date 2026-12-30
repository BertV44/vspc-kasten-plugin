// @vitest-environment jsdom
import React from 'react';
import { cleanup, fireEvent, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { renderInShell } from './render';

const api = { getDetail: vi.fn(), refresh: vi.fn(), getHistory: vi.fn() };

// A stable t, as react-i18next gives (a new one on every render would rerun every effect that uses it).
// Built in vi.hoisted: importing ./render from the factory would deadlock, since the UI kit imports react-i18next.
const translation = vi.hoisted(() => {
    const texts = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;
    return { t: (selector: (lang: Record<string, string>) => string) => selector(texts) };
});
vi.mock('react-i18next', () => ({ useTranslation: () => translation }));
vi.mock('../src/api', async () => ({ ...(await vi.importActual<typeof import('../src/api')>('../src/api')), useKastenApi: () => api }));

const { ClusterPanel, percent, restorePointColumns, trendColumns } = await import('../src/views/ClusterPanel');

const detail = {
    cluster: {
        id: 'c1',
        name: 'prod-paris',
        endpoint: 'https://api.prod-paris.example:6443',
        kastenNamespace: 'kasten-io',
        hasCaCertificate: true,
        token: { state: 'Valid', expiresAt: '2027-03-24T09:12:00Z', fromClaim: true },
    },
    health: { state: 'Critical', reasons: ['ActionsFailed', 'ProfileInvalid'] },
    status: {
        id: 'c1',
        name: 'prod-paris',
        checkedAt: '2026-12-29T10:05:00Z',
        token: { state: 'Valid', fromClaim: true },
        report: { latest: { name: 'r', k10Version: '9.0.13', licensing: { status: 'Valid', nodeCount: 12, nodeLimit: 505 } }, truncated: false },
        policies: { items: [], truncated: false },
        profiles: { truncated: false, error: { kind: 'Forbidden', httpStatus: 403 } },
        actions: [{ kind: 'backup', since: '2026-12-28T10:05:00Z', byState: { Complete: 118, Failed: 2 }, failures: [], truncated: false }],
    },
};

const history = (days: number, reads = 12) => ({
    clusterId: 'c1',
    days,
    from: '2026-12-23T00:00:00Z',
    to: '2026-12-29T10:05:00Z',
    reads,
    successRate: 0.975,
    series: [
        { date: '2026-12-28', reads: 6, worst: 'Critical', failed: 2, completed: 40 },
        { date: '2026-12-29', reads: 6, worst: 'Healthy', failed: 0, completed: 38 },
    ],
});

describe('ClusterPanel', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        api.getDetail.mockResolvedValue(detail);
        api.refresh.mockResolvedValue(detail);
        api.getHistory.mockImplementation((_id: string, days: number) => Promise.resolve(history(days)));
    });

    afterEach(cleanup);

    it('shows the reasons, the report and the part that could not be read', async () => {
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getAllByText('REASON_ACTIONS_FAILED').length).toBeGreaterThan(0));
        expect(api.getDetail).toHaveBeenCalledWith('c1');
        // The kit can render a notice twice for a moment while the panel loads: presence is what counts.
        expect(view.getAllByText('REASON_PROFILE_INVALID').length).toBeGreaterThan(0);
        expect(view.getByText('https://api.prod-paris.example:6443')).toBeInTheDocument();
        expect(view.getByText('9.0.13')).toBeInTheDocument();
        expect(view.getByText('Complete 118, Failed 2')).toBeInTheDocument();
        expect(view.getAllByText('READ_ERROR_FORBIDDEN (HTTP 403)').length).toBeGreaterThan(0);
    });

    it('says so when the details stand on the last recorded read, with its time and version and no sections', async () => {
        api.getDetail.mockResolvedValue({
            cluster: detail.cluster,
            health: detail.health,
            fromHistory: true,
            checkedAt: '2026-12-29T09:55:00Z',
            k10Version: '9.0.13',
        });
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getAllByText('DETAIL_FROM_HISTORY').length).toBeGreaterThan(0));
        expect(view.getAllByText('REASON_ACTIONS_FAILED').length).toBeGreaterThan(0);
        expect(view.getByText('FROM_HISTORY')).toBeInTheDocument();
        expect(view.getByText('9.0.13')).toBeInTheDocument();
        expect(view.queryByText('NOT_READ_YET')).not.toBeInTheDocument();
        expect(view.queryByText('POLICIES')).not.toBeInTheDocument();
    });

    it('does not say from history for a live read', async () => {
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getAllByText('REASON_ACTIONS_FAILED').length).toBeGreaterThan(0));
        expect(view.queryByText('DETAIL_FROM_HISTORY')).not.toBeInTheDocument();
        expect(view.queryByText('FROM_HISTORY')).not.toBeInTheDocument();
    });

    it('shows the linked company in the details, the uid marked unknown, or a dash', async () => {
        api.getDetail.mockResolvedValue({ ...detail, cluster: { ...detail.cluster, companyUid: 'co-1', companyName: 'Acme' } });
        const named = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);
        await waitFor(() => expect(named.getByText('Acme')).toBeInTheDocument());
        named.unmount();

        api.getDetail.mockResolvedValue({ ...detail, cluster: { ...detail.cluster, companyUid: 'co-2', companyUnknown: true } });
        const gone = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);
        await waitFor(() => expect(gone.getByText('COMPANY_UNKNOWN')).toBeInTheDocument());
    });

    it('reads the cluster again on Refresh and tells the page', async () => {
        const onRefreshed = vi.fn();
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={onRefreshed} />);
        await waitFor(() => expect(view.getAllByText('REASON_ACTIONS_FAILED').length).toBeGreaterThan(0));

        fireEvent.click([...document.querySelectorAll('button')].find(button => button.textContent?.trim() === 'REFRESH')!);

        await waitFor(() => expect(api.refresh).toHaveBeenCalledWith('c1'));
        await waitFor(() => expect(onRefreshed).toHaveBeenCalled());
    });

    // jsdom has no layout, so the grid draws no rows: the trend is proved by what it asks, by the text around
    // the table and by the cell functions of the columns.
    it('shows the trend of 7 days, and asks for 30 days from the selector', async () => {
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(api.getHistory).toHaveBeenCalledWith('c1', 7));
        await waitFor(() => expect(view.getByText('TREND_SUCCESS_RATE')).toBeInTheDocument());
        expect(view.getByText('TRENDS', { selector: 'h2' })).toBeInTheDocument();
        expect(view.getByText('TREND_NOTE')).toBeInTheDocument();

        // The tab bar draws each title twice (a hidden copy measures the overflow): click the first, which is the visible one.
        fireEvent.click(view.getAllByText('TREND_DAYS_30')[0]);

        await waitFor(() => expect(api.getHistory).toHaveBeenCalledWith('c1', 30));
    });

    it('loads the trend again after a refresh', async () => {
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);
        await waitFor(() => expect(api.getHistory).toHaveBeenCalledTimes(1));
        api.refresh.mockResolvedValue({ ...detail, status: { ...detail.status, checkedAt: '2026-12-29T10:10:00Z' } });

        fireEvent.click([...document.querySelectorAll('button')].find(button => button.textContent?.trim() === 'REFRESH')!);

        await waitFor(() => expect(api.getHistory).toHaveBeenCalledTimes(2));
        expect(view.getByText('TREND_NOTE')).toBeInTheDocument();
    });

    it('says so when no read was recorded in the period', async () => {
        api.getHistory.mockImplementation((_id: string, days: number) => Promise.resolve({ ...history(days, 0), successRate: null, series: [] }));
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getByText('TREND_EMPTY')).toBeInTheDocument());
        expect(view.queryByText('TREND_SUCCESS_RATE')).not.toBeInTheDocument();
    });

    it('shows a failed trend load without hiding the cluster details', async () => {
        api.getHistory.mockRejectedValue({ errors: [] });
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getByText('LOAD_FAILED')).toBeInTheDocument());
        expect(view.getAllByText('REASON_ACTIONS_FAILED').length).toBeGreaterThan(0);
    });

    it('writes the success rate with one decimal, cut down', () => {
        expect(percent(0.975)).toBe('97.5');
        expect(percent(1)).toBe('100');
        expect(percent(0.9996)).toBe('99.9');
    });

    // Shares that the floating point product misses by a hair (0.57 * 1000 is 569.99...): never 0.1 less than the exact value.
    it('does not lose a tenth to floating point error', () => {
        expect(percent(0.57)).toBe('57');
        expect(percent(0.29)).toBe('29');
        expect(percent(0.58)).toBe('58');
        expect(percent(0.285)).toBe('28.5');
        expect(percent(0.1 + 0.2)).toBe('30');
        expect(percent(57 / 100)).toBe('57');
        expect(percent(0)).toBe('0');
        expect(percent(0.9999999)).toBe('99.9');
    });

    it('cuts every ratio of counts to the exact tenth of a percent', () => {
        const format = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });
        // One assertion for the 45,000 ratios: the list of wrong ones, which also names them on a failure.
        const wrong: string[] = [];
        for (let total = 1; total <= 300; total++) {
            for (let completed = 0; completed <= total; completed++) {
                // Integer arithmetic only: the share in tenths of a percent, cut down.
                const exact = Math.floor((completed * 1000) / total);
                const shown = percent(completed / total);
                if (shown !== format.format(exact / 10)) {
                    wrong.push(`${completed}/${total}: ${shown}`);
                }
            }
        }
        expect(wrong).toEqual([]);
    });

    it('draws a day of the trend', () => {
        const [date, reads, worst, failed, completed] = trendColumns(translation.t as never);
        const day = { date: '2026-12-28', reads: 6, worst: 'Critical' as const, failed: 2, completed: 40 };
        const empty = { date: '2026-12-27', reads: 0 };

        expect([date, reads, failed, completed].map(column => (column.cell as (row: typeof day) => unknown)(day))).toEqual(['2026-12-28', 6, 2, 40]);
        expect([failed, completed, worst].map(column => (column.cell as (row: typeof empty) => unknown)(empty))).toEqual(['-', '-', '-']);
    });

    const withRestorePoints = (restorePoints: unknown) => ({ ...detail, status: { ...detail.status, restorePoints } });

    it('shows the restore point freshness per application namespace', async () => {
        api.getDetail.mockResolvedValue(withRestorePoints({
            items: [{ namespace: 'legacy', newest: '2026-12-20T10:00:00Z', count: 3, policies: ['weekly'], stale: true }],
            truncated: false,
            capped: true,
            namespaceCount: 250,
            staleCount: 1,
        }));
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getByText('RESTORE_POINTS', { selector: 'h2' })).toBeInTheDocument());
        expect(view.getByText('RESTORE_POINTS_SUMMARY')).toBeInTheDocument();
        expect(view.getAllByText('RESTORE_POINTS_CAPPED').length).toBeGreaterThan(0);
        expect(view.getByText('RESTORE_POINTS_NOTE')).toBeInTheDocument();
        expect(view.queryByText('RESTORE_POINTS_FORBIDDEN')).not.toBeInTheDocument();
    });

    it('says which right is missing when restore points are forbidden', async () => {
        api.getDetail.mockResolvedValue(withRestorePoints({
            truncated: false,
            capped: false,
            namespaceCount: 0,
            staleCount: 0,
            error: { kind: 'Forbidden', httpStatus: 403 },
        }));
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getAllByText('RESTORE_POINTS_FORBIDDEN').length).toBeGreaterThan(0));
        expect(view.queryByText('RESTORE_POINTS_SUMMARY')).not.toBeInTheDocument();
    });

    it('draws a restore point row', () => {
        const [namespace, newest, state, count, policies] = restorePointColumns(translation.t as never);
        const stale = { namespace: 'legacy', newest: '2026-12-20T10:00:00Z', count: 3, policies: ['weekly', 'daily'], stale: true };
        const fresh = { ...stale, stale: false, newest: undefined };

        expect([namespace, count, policies].map(column => (column.cell as (row: typeof stale) => unknown)(stale))).toEqual(['legacy', 3, 'weekly, daily']);
        expect(newest.sorterFn!(stale as never, fresh as never)).toBeGreaterThan(0);
        expect(state.sorterFn!(stale as never, fresh as never)).toBeGreaterThan(0);
    });
});
