import type { ClusterOverview, HealthState } from '../api';

export const healthStates: HealthState[] = ['Healthy', 'Warning', 'Critical', 'Unknown'];

/** The clusters counted per health state, every state present. Pure: the service decides each state. */
export const countByHealth = (rows: ClusterOverview[]): Record<HealthState, number> => {
    const counts: Record<HealthState, number> = { Healthy: 0, Warning: 0, Critical: 0, Unknown: 0 };
    for (const row of rows) {
        counts[row.health.state] += 1;
    }
    return counts;
};

export interface NodeTotals {
    /** Nodes in use over the clusters that have a count. */
    used: number;
    /** Clusters with a node count. */
    counted: number;
    /** Clusters without one: no Kasten report yet, or a row from the history. */
    missing: number;
}

/**
 * The licensed nodes in use over every cluster. Only the counts are added: each Kasten license is separate, so a sum
 * of the limits would mean nothing.
 */
export const nodeTotals = (rows: ClusterOverview[]): NodeTotals => {
    const totals: NodeTotals = { used: 0, counted: 0, missing: 0 };
    for (const row of rows) {
        if (row.nodeCount == null) {
            totals.missing += 1;
        } else {
            totals.used += row.nodeCount;
            totals.counted += 1;
        }
    }
    return totals;
};

/** The clusters to look at first: Critical, then Warning, by name. A cluster not read yet is not one of them. */
export const attentionList = (rows: ClusterOverview[]): ClusterOverview[] =>
    rows
        .filter(row => row.health.state === 'Critical' || row.health.state === 'Warning')
        .sort((a, b) => (a.health.state === b.health.state ? a.name.localeCompare(b.name) : a.health.state === 'Critical' ? -1 : 1));

export interface ActivityTotals {
    failedActions: number;
    completedActions: number;
    pausedPolicies: number;
    /** Tokens that are missing, expired or expire soon. */
    tokensToRenew: number;
}

/** The counts of the last 24 hours and of the clusters, over every cluster. A cluster without a count adds nothing. */
export const activityTotals = (rows: ClusterOverview[]): ActivityTotals => ({
    failedActions: rows.reduce((sum, row) => sum + (row.failedActions ?? 0), 0),
    completedActions: rows.reduce((sum, row) => sum + (row.completedActions ?? 0), 0),
    pausedPolicies: rows.reduce((sum, row) => sum + (row.pausedPolicyCount ?? 0), 0),
    tokensToRenew: rows.filter(row => row.token.state !== 'Valid').length,
});
