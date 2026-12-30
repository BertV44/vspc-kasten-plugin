import React from 'react';
import { designTokens, Text, TEXT_SIZE, TEXT_WEIGHT } from '@veeam/components';
import { useTranslation } from 'react-i18next';
import styled from 'styled-components';

import type { ClusterOverview } from '../api';
import { HealthLine, reasonText } from './status';
import { activityTotals, attentionList, nodeTotals } from './summary';

/** Chips shown before "and N more": the card stays short with many clusters. */
const MaxChips = 8;

const Cards = styled.div`
    display: grid;
    grid-template-columns: minmax(0, 1fr) minmax(160px, auto) minmax(220px, auto);
    gap: ${designTokens.spacingS8.getVar()};

    @media (max-width: 900px) {
        grid-template-columns: 1fr;
    }
`;

const Card = styled.div<{ $alert?: 'error' | 'warning' }>`
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 6px;
    box-sizing: border-box;
    min-height: 104px;
    padding: 12px 16px;
    border-left: 4px solid ${({ $alert }) => ($alert === 'error'
        ? designTokens.colorStrokeStatusError1.getVar()
        : $alert === 'warning' ? designTokens.colorStrokeStatusWarning.getVar() : 'transparent')};
    border-radius: ${designTokens.widgetBorderRadius.getVar()};
    background-color: ${designTokens.colorBackgroundDefaultTertiary.getVar()};
`;

const Chips = styled.div`
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 6px;
`;

// Not a button: the page is in a frame of the portal, and the plugin window is opened by the link under the widgets.
const Chip = styled.span`
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 3px 10px;
    border: 1px solid ${designTokens.colorStrokeDefaultDefault.getVar()};
    border-radius: 14px;
`;

const Line = styled.div`
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 24px;
`;

/**
 * What to look at first, from the overview only: the clusters that are not healthy with their first reason, the
 * failed actions of the last 24 hours, and a few counts over every cluster.
 */
export const SummaryCards: React.FC<{ rows: ClusterOverview[] }> = ({ rows }) => {
    const { t } = useTranslation();
    const attention = attentionList(rows);
    const activity = activityTotals(rows);
    const nodes = nodeTotals(rows);
    const alert = attention.length === 0 ? undefined : attention[0].health.state === 'Critical' ? 'error' : 'warning';
    const numbers: [string, number][] = [
        [t($ => $.CLUSTERS), rows.length],
        [t($ => $.TOKENS_TO_RENEW), activity.tokensToRenew],
        [t($ => $.PAUSED_POLICIES), activity.pausedPolicies],
        [t($ => $.NODES_IN_USE), nodes.used],
    ];

    return (
        <Cards>
            <Card $alert={alert}>
                <Text size={TEXT_SIZE.l} weight={TEXT_WEIGHT.semiBold}>
                    {attention.length > 0 ? t($ => $.ATTENTION_TITLE, { count: attention.length }) : t($ => $.ATTENTION_NONE)}
                </Text>
                {attention.length > 0 && (
                    <Chips>
                        {attention.slice(0, MaxChips).map(row => (
                            <Chip key={row.id}>
                                <HealthLine state={row.health.state} />
                                <Text weight={TEXT_WEIGHT.semiBold}>{row.name}</Text>
                                {row.health.reasons.length > 0 && (
                                    <Text>
                                        {row.health.reasons.length > 1
                                            ? t($ => $.REASON_AND_MORE, { reason: reasonText(t, row.health.reasons[0]), count: row.health.reasons.length - 1 })
                                            : reasonText(t, row.health.reasons[0])}
                                    </Text>
                                )}
                            </Chip>
                        ))}
                        {attention.length > MaxChips && <Text>{t($ => $.ATTENTION_MORE, { count: attention.length - MaxChips })}</Text>}
                    </Chips>
                )}
            </Card>
            <Card $alert={activity.failedActions > 0 ? 'error' : undefined}>
                <Text size={TEXT_SIZE.xl} weight={TEXT_WEIGHT.semiBold}>{`${activity.failedActions}`}</Text>
                <Text>{t($ => $.FAILED_ACTIONS_24H)}</Text>
            </Card>
            <Card>
                {numbers.map(([label, count]) => (
                    <Line key={label}>
                        <Text>{label}</Text>
                        <Text weight={TEXT_WEIGHT.semiBold}>{`${count}`}</Text>
                    </Line>
                ))}
            </Card>
        </Cards>
    );
};
