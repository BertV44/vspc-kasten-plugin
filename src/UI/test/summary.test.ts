import { describe, expect, test } from 'vitest';

import type { ClusterOverview, HealthState } from '../src/api';
import { activityTotals, attentionList, countByHealth, nodeTotals } from '../src/views/summary';

const row = (state: HealthState) => ({ health: { state, reasons: [] } }) as unknown as ClusterOverview;

describe('countByHealth', () => {
    test('counts every state, the empty ones as zero', () => {
        expect(countByHealth([row('Critical'), row('Healthy'), row('Healthy')])).toEqual({ Healthy: 2, Warning: 0, Critical: 1, Unknown: 0 });
        expect(countByHealth([])).toEqual({ Healthy: 0, Warning: 0, Critical: 0, Unknown: 0 });
    });
});

describe('nodeTotals', () => {
    const nodes = (nodeCount: number | null) => ({ nodeCount, nodeLimit: 505 }) as unknown as ClusterOverview;

    test('adds the node counts, and counts the clusters without one apart', () => {
        expect(nodeTotals([nodes(1), nodes(12), nodes(null)])).toEqual({ used: 13, counted: 2, missing: 1 });
        expect(nodeTotals([nodes(0)])).toEqual({ used: 0, counted: 1, missing: 0 });
        expect(nodeTotals([])).toEqual({ used: 0, counted: 0, missing: 0 });
    });
});

describe('attentionList', () => {
    const named = (name: string, state: HealthState) => ({ name, health: { state, reasons: [] } }) as unknown as ClusterOverview;

    test('lists Critical then Warning, by name, and leaves out Healthy and not read yet', () => {
        const rows = [named('b', 'Warning'), named('z', 'Critical'), named('a', 'Warning'), named('c', 'Healthy'), named('d', 'Unknown'), named('y', 'Critical')];
        expect(attentionList(rows).map(row => row.name)).toEqual(['y', 'z', 'a', 'b']);
    });
});

describe('activityTotals', () => {
    test('adds the counts of every cluster, a missing count as zero, and counts the tokens that are not valid', () => {
        const rows = [
            { failedActions: 2, completedActions: 10, pausedPolicyCount: 1, token: { state: 'Valid' } },
            { failedActions: null, completedActions: 5, pausedPolicyCount: null, token: { state: 'ExpiringSoon' } },
            { token: { state: 'Missing' } },
        ] as unknown as ClusterOverview[];
        expect(activityTotals(rows)).toEqual({ failedActions: 2, completedActions: 15, pausedPolicies: 1, tokensToRenew: 2 });
    });
});
