// @vitest-environment jsdom
import React from 'react';
import { cleanup, fireEvent, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { renderInShell } from './render';

const api = { getDetail: vi.fn(), refresh: vi.fn() };

// A stable t, as react-i18next gives (a new one on every render would rerun every effect that uses it).
// Built in vi.hoisted: importing ./render from the factory would deadlock, since the UI kit imports react-i18next.
const translation = vi.hoisted(() => {
    const texts = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;
    return { t: (selector: (lang: Record<string, string>) => string) => selector(texts) };
});
vi.mock('react-i18next', () => ({ useTranslation: () => translation }));
vi.mock('../src/api', async () => ({ ...(await vi.importActual<typeof import('../src/api')>('../src/api')), useKastenApi: () => api }));

const { ClusterPanel } = await import('../src/views/ClusterPanel');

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

describe('ClusterPanel', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        api.getDetail.mockResolvedValue(detail);
        api.refresh.mockResolvedValue(detail);
    });

    afterEach(cleanup);

    it('shows the reasons, the report and the part that could not be read', async () => {
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={vi.fn()} />);

        await waitFor(() => expect(view.getByText('REASON_ACTIONS_FAILED')).toBeInTheDocument());
        expect(api.getDetail).toHaveBeenCalledWith('c1');
        expect(view.getByText('REASON_PROFILE_INVALID')).toBeInTheDocument();
        expect(view.getByText('https://api.prod-paris.example:6443')).toBeInTheDocument();
        expect(view.getByText('9.0.13')).toBeInTheDocument();
        expect(view.getByText('Complete 118, Failed 2')).toBeInTheDocument();
        expect(view.getByText('READ_ERROR_FORBIDDEN (HTTP 403)')).toBeInTheDocument();
    });

    it('reads the cluster again on Refresh and tells the page', async () => {
        const onRefreshed = vi.fn();
        const view = renderInShell(<ClusterPanel clusterId='c1' name='prod-paris' onClose={vi.fn()} onRefreshed={onRefreshed} />);
        await waitFor(() => expect(view.getByText('REASON_ACTIONS_FAILED')).toBeInTheDocument());

        fireEvent.click([...document.querySelectorAll('button')].find(button => button.textContent?.trim() === 'REFRESH')!);

        await waitFor(() => expect(api.refresh).toHaveBeenCalledWith('c1'));
        await waitFor(() => expect(onRefreshed).toHaveBeenCalled());
    });
});
