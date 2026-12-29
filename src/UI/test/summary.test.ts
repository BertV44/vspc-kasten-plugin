import { describe, expect, test } from 'vitest';

import type { ClusterOverview, HealthState } from '../src/api';
import { countByHealth } from '../src/views/summary';

const row = (state: HealthState) => ({ health: { state, reasons: [] } }) as unknown as ClusterOverview;

describe('countByHealth', () => {
    test('counts every state, the empty ones as zero', () => {
        expect(countByHealth([row('Critical'), row('Healthy'), row('Healthy')])).toEqual({ Healthy: 2, Warning: 0, Critical: 1, Unknown: 0 });
        expect(countByHealth([])).toEqual({ Healthy: 0, Warning: 0, Critical: 0, Unknown: 0 });
    });
});
