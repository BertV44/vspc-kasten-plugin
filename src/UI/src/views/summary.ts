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
