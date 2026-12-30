import React from 'react';
import { STACK_DIRECTION, STACK_GAP, StackView, Text } from '@veeam/components';
import { useTranslation } from 'react-i18next';

import type { ClusterOverview } from '../api';
import { nodeTotals } from './summary';

/** The licensed nodes in use over every cluster, as one line, and how many clusters have no count. */
export const NodeTotalsLine: React.FC<{ rows: ClusterOverview[] }> = ({ rows }) => {
    const { t } = useTranslation();
    const totals = nodeTotals(rows);
    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
            <Text>{t($ => $.NODES_TOTAL, { used: totals.used, counted: totals.counted, total: rows.length })}</Text>
            {totals.missing > 0 && <Text>{t($ => $.NODES_MISSING, { count: totals.missing })}</Text>}
        </StackView>
    );
};
