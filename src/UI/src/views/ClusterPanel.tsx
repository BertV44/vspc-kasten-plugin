import React, { useCallback, useEffect, useState } from 'react';
import {
    ACTION_VIEW,
    FieldLayout,
    FormLayout,
    GRID_CORE_HEIGHT_MODE,
    NOTEBAR_STATUS,
    SIDE_PANEL_SIZE,
    SidePanel,
    STACK_DIRECTION,
    STACK_GAP,
    StackView,
    TabBar,
    Text,
} from '@veeam/components';
import { Grid, Heading, NoteBarSh, SortingMode } from '@veeam-vspc/shared/components';
import type { GridColumnProps } from '@veeam-vspc/shared/components';
import { Limits } from '@veeam-vspc/shared/vspc/core';
import { StatusTypes } from '@veeam-vspc/shared/vspc/helpers';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';

import { errorMessage, useKastenApi } from '../api';
import type { ActionFailure, ActionSummary, ClusterDetail, ClusterHistory, HistoryDay, PolicyStatus, ProfileStatus, ReadError, RestorePointNamespace, RestorePointSection } from '../api';
import { companyLabel } from './cluster-form';
import { DateText, HealthLine, readErrorText, reasonText, StatusLine, TokenLine } from './status';


/** A grid over rows already loaded: no paging, no polling, sorted in the browser. */
const LocalGrid = <T,>({ rows, columns, label, empty, idOf }: {
    rows: T[];
    columns: GridColumnProps<T>[];
    label: string;
    empty: string;
    idOf: (row: T) => string;
}) => {
    const keyed = rows.map(row => ({ ...row, rowKey: idOf(row) }));
    return (
        <Grid
            columns={columns as GridColumnProps<T & { rowKey: string }>[]}
            data={() => Promise.resolve({ data: keyed, meta: { pagingInfo: { total: keyed.length } } })}
            sortingMode={SortingMode.Local}
            disablePagination
            disableAutoUpdate
            paginationLimit={Limits.MaxInteger32}
            heightMode={{ mode: GRID_CORE_HEIGHT_MODE.byMinMaxRowsCount, minRowsCount: 1, maxRowsCount: 8 }}
            selection={{ field: 'rowKey', checkbox: false, multiple: false }}
            accessibility={{ grid: { ariaLabel: label } }}
            texts={{ empty }}
        />
    );
};

const policyColumns = (t: TFunction): GridColumnProps<PolicyStatus>[] => [
    { id: 'name', title: t($ => $.COLUMN_NAME), cell: row => row.name, minWidth: 160 },
    { id: 'frequency', title: t($ => $.COLUMN_FREQUENCY), cell: row => row.frequency, width: 110 },
    { id: 'actions', title: t($ => $.COLUMN_ACTIONS), cell: row => [...new Set(row.actions)].join(', '), width: 130, isSortable: false },
    { id: 'paused', title: t($ => $.COLUMN_PAUSED), cell: row => (row.paused ? t($ => $.YES) : t($ => $.NO)), width: 80 },
    { id: 'validation', title: t($ => $.COLUMN_VALIDATION), cell: row => <StatusLine status={row.validation} text={row.validation ?? '-'} />, width: 120 },
    {
        id: 'lastRun',
        title: t($ => $.COLUMN_LAST_RUN),
        cell: row => (row.lastRun ? <StatusLine status={row.lastRun.state} text={row.lastRun.state ?? '-'} /> : null),
        width: 120,
        isSortable: false,
    },
    { id: 'lastRunStart', title: t($ => $.COLUMN_STARTED), cell: row => <DateText value={row.lastRun?.startTime} />, width: 160, isSortable: false },
];

const profileColumns = (t: TFunction): GridColumnProps<ProfileStatus>[] => [
    { id: 'name', title: t($ => $.COLUMN_NAME), cell: row => row.name, minWidth: 160 },
    { id: 'type', title: t($ => $.COLUMN_TYPE), cell: row => row.type, width: 120 },
    { id: 'validation', title: t($ => $.COLUMN_VALIDATION), cell: row => <StatusLine status={row.validation} text={row.validation ?? '-'} />, width: 140 },
];

export const restorePointColumns = (t: TFunction): GridColumnProps<RestorePointNamespace>[] => [
    { id: 'namespace', title: t($ => $.COLUMN_APPLICATION), cell: row => row.namespace, minWidth: 160 },
    {
        id: 'newest',
        title: t($ => $.COLUMN_NEWEST_RESTORE_POINT),
        cell: row => <DateText value={row.newest} />,
        sorterFn: (a, b) => (a.newest ?? '').localeCompare(b.newest ?? ''),
        width: 170,
    },
    {
        id: 'state',
        title: t($ => $.COLUMN_RESTORE_POINT_STATE),
        cell: row => <StatusLine status={row.stale ? StatusTypes.Warning : StatusTypes.Success} text={row.stale ? t($ => $.RESTORE_POINT_STALE) : t($ => $.RESTORE_POINT_RECENT)} />,
        sorterFn: (a, b) => Number(a.stale) - Number(b.stale),
        width: 110,
    },
    { id: 'count', title: t($ => $.COLUMN_RESTORE_POINT_COUNT), cell: row => row.count, sorterFn: (a, b) => a.count - b.count, width: 130 },
    { id: 'policies', title: t($ => $.COLUMN_POLICIES), cell: row => row.policies.join(', '), minWidth: 160, isSortable: false },
];

const failureColumns = (t: TFunction): GridColumnProps<ActionFailure & { kind: string }>[] => [
    { id: 'kind', title: t($ => $.COLUMN_KIND), cell: row => row.kind, width: 80 },
    { id: 'startTime', title: t($ => $.COLUMN_STARTED), cell: row => <DateText value={row.startTime} />, width: 160, isSortable: false },
    { id: 'policy', title: t($ => $.COLUMN_POLICY), cell: row => row.policy, width: 140 },
    { id: 'appNamespace', title: t($ => $.COLUMN_APPLICATION), cell: row => row.appNamespace ?? row.namespace, width: 140 },
    { id: 'error', title: t($ => $.COLUMN_ERROR), cell: row => row.error, minWidth: 240, isSortable: false },
];

export const trendColumns = (t: TFunction): GridColumnProps<HistoryDay>[] => [
    { id: 'date', title: t($ => $.DATE), cell: row => row.date, sorterFn: (a, b) => a.date.localeCompare(b.date), width: 120 },
    { id: 'reads', title: t($ => $.COLUMN_READS), cell: row => row.reads, sorterFn: (a, b) => a.reads - b.reads, width: 90 },
    {
        id: 'worst',
        title: t($ => $.COLUMN_HEALTH),
        cell: row => (row.worst ? <HealthLine state={row.worst} /> : '-'),
        isSortable: false,
        width: 140,
    },
    { id: 'failed', title: t($ => $.COLUMN_PEAK_FAILED), cell: row => row.failed ?? '-', sorterFn: (a, b) => (a.failed ?? -1) - (b.failed ?? -1), width: 130 },
    { id: 'completed', title: t($ => $.COLUMN_PEAK_COMPLETED), cell: row => row.completed ?? '-', sorterFn: (a, b) => (a.completed ?? -1) - (b.completed ?? -1), width: 150 },
];

/**
 * A share of 0 to 1 as a percent with one decimal, cut down so that 99.96 never shows as 100. The share is first rounded to
 * a whole number of billionths, which removes the floating error (0.57 * 1000 is 569.99...), then cut to tenths of a percent
 * with integer arithmetic.
 */
export const percent = (rate: number) => {
    const tenths = Math.floor(Math.round(rate * 1e9) / 1e6);
    return new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 }).format(tenths / 10);
};

/**
 * The daily series of the cluster over 7 or 30 days, as a table: no chart of the UI kit was checked in a
 * VSPC page for a time series. It reads the recorded history, never the cluster, and loads again when the
 * cluster is read (`version`).
 */
const Trends: React.FC<{ clusterId: string; version?: string }> = ({ clusterId, version }) => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const [days, setDays] = useState<7 | 30>(7);
    const [history, setHistory] = useState<ClusterHistory>();
    const [error, setError] = useState<string>();

    useEffect(() => {
        let current = true;
        setError(undefined);
        api.getHistory(clusterId, days)
            .then(next => current && setHistory(next))
            .catch(reason => current && (setHistory(undefined), setError(errorMessage(reason, t($ => $.LOAD_FAILED)))));
        return () => {
            current = false;
        };
    }, [api, clusterId, days, version, t]);

    const rows = history && history.days === days ? [...history.series].reverse() : undefined;
    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
            <Heading level={2}>{t($ => $.TRENDS)}</Heading>
            <TabBar
                items={[
                    { title: t($ => $.TREND_DAYS_7), active: days === 7, onClick: () => setDays(7) },
                    { title: t($ => $.TREND_DAYS_30), active: days === 30, onClick: () => setDays(30) },
                ]}
            />
            {error && <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{error}</NoteBarSh>}
            {rows && history?.reads === 0 && <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.TREND_EMPTY)}</NoteBarSh>}
            {rows && history && history.reads > 0 && (
                <>
                    {history.successRate != null && <Text>{t($ => $.TREND_SUCCESS_RATE, { rate: percent(history.successRate!) })}</Text>}
                    <LocalGrid rows={rows} columns={trendColumns(t)} label={t($ => $.TRENDS)} empty={t($ => $.NO_DATA_TO_DISPLAY)} idOf={row => row.date} />
                    <Text>{t($ => $.TREND_NOTE)}</Text>
                </>
            )}
        </StackView>
    );
};

const SectionError: React.FC<{ error?: ReadError | null; truncated?: boolean }> = ({ error, truncated }) => {
    const { t } = useTranslation();
    if (error) {
        return <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{readErrorText(t, error)}</NoteBarSh>;
    }
    return truncated ? <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{t($ => $.LIST_TRUNCATED)}</NoteBarSh> : null;
};

/** Restore point freshness per application namespace. Without the right on restorepoints the section says which one is missing. */
export const RestorePoints: React.FC<{ section: RestorePointSection }> = ({ section }) => {
    const { t } = useTranslation();
    return (
        <>
            <Heading level={2}>{t($ => $.RESTORE_POINTS)}</Heading>
            {section.error?.kind === 'Forbidden' && <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{t($ => $.RESTORE_POINTS_FORBIDDEN)}</NoteBarSh>}
            {section.error?.kind !== 'Forbidden' && <SectionError error={section.error} truncated={section.truncated} />}
            {section.capped && section.items && (
                <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.RESTORE_POINTS_CAPPED, { shown: section.items.length, total: section.namespaceCount })}</NoteBarSh>
            )}
            {section.items && (
                <>
                    <Text>{t($ => $.RESTORE_POINTS_SUMMARY, { count: section.namespaceCount, stale: section.staleCount })}</Text>
                    <LocalGrid
                        rows={section.items}
                        columns={restorePointColumns(t)}
                        label={t($ => $.RESTORE_POINTS)}
                        empty={t($ => $.NO_DATA_TO_DISPLAY)}
                        idOf={row => row.namespace}
                    />
                    <Text>{t($ => $.RESTORE_POINTS_NOTE)}</Text>
                </>
            )}
        </>
    );
};

const countsText = (summary: ActionSummary) =>
    Object.entries(summary.byState ?? {}).map(([state, count]) => `${state} ${count}`).join(', ') || '0';

const Details: React.FC<{ detail: ClusterDetail }> = ({ detail }) => {
    const { t } = useTranslation();
    const status = detail.status;
    const report = status?.report.latest;
    // Until the service has read the cluster, the last recorded read stands in: its time and version, and no details.
    const checkedAt = status?.checkedAt ?? detail.checkedAt;
    const k10Version = report?.k10Version ?? detail.k10Version;
    const licensing = report?.licensing;
    const compliance = report?.compliance;
    const failures = (status?.actions ?? []).flatMap(summary => (summary.failures ?? []).map(failure => ({ ...failure, kind: summary.kind })));
    const actionText = (kind: ActionSummary['kind']) => ({ run: t($ => $.ACTIONS_RUN), backup: t($ => $.ACTIONS_BACKUP), export: t($ => $.ACTIONS_EXPORT) })[kind];

    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
            {detail.health.reasons.map(reason => (
                <NoteBarSh key={reason} status={detail.health.state === 'Critical' ? NOTEBAR_STATUS.error : NOTEBAR_STATUS.warning} compact>
                    {reasonText(t, reason)}
                </NoteBarSh>
            ))}
            {detail.cluster.token.state === 'Missing'
                ? <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{t($ => $.TOKEN_MISSING_HINT)}</NoteBarSh>
                : detail.fromHistory
                    ? <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.DETAIL_FROM_HISTORY)}</NoteBarSh>
                    : !status && <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.NOT_READ_YET)}</NoteBarSh>}

            <FormLayout inlineLabel>
                <FieldLayout label={t($ => $.COLUMN_HEALTH)}><HealthLine state={detail.health.state} /></FieldLayout>
                <FieldLayout label={t($ => $.COLUMN_ENDPOINT)}><Text>{detail.cluster.endpoint}</Text></FieldLayout>
                <FieldLayout label={t($ => $.FIELD_NAMESPACE)}><Text>{detail.cluster.kastenNamespace}</Text></FieldLayout>
                <FieldLayout label={t($ => $.FIELD_COMPANY)}>
                    <Text>{companyLabel(detail.cluster, uid => t($ => $.COMPANY_UNKNOWN, { uid })) || '-'}</Text>
                </FieldLayout>
                <FieldLayout label={t($ => $.COLUMN_TOKEN)}><TokenLine token={detail.cluster.token} /></FieldLayout>
                <FieldLayout label={t($ => $.COLUMN_CHECKED_AT)}>
                    {detail.fromHistory
                        ? <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s}><DateText value={checkedAt} /><Text>{t($ => $.FROM_HISTORY)}</Text></StackView>
                        : <DateText value={checkedAt} />}
                </FieldLayout>
                <FieldLayout label={t($ => $.COLUMN_K10_VERSION)}><Text>{k10Version ?? '-'}</Text></FieldLayout>
                <FieldLayout label={t($ => $.LICENSE)}>
                    <Text>
                        {licensing
                            ? t($ => $.LICENSE_TEXT, { status: licensing.status ?? '-', nodes: licensing.nodeCount ?? '-', limit: licensing.nodeLimit ?? '-' })
                            : '-'}
                    </Text>
                </FieldLayout>
                <FieldLayout label={t($ => $.COMPLIANCE)}>
                    <Text>
                        {compliance
                            ? t($ => $.COMPLIANCE_TEXT, {
                                compliant: compliance.compliantCount ?? '-',
                                nonCompliant: compliance.nonCompliantCount ?? '-',
                                unmanaged: compliance.unmanagedCount ?? '-',
                            })
                            : '-'}
                    </Text>
                </FieldLayout>
                <FieldLayout label={t($ => $.REPORT_TIME)}><DateText value={report?.reportTime} /></FieldLayout>
            </FormLayout>
            {status && <SectionError error={status.report.error} />}

            {status && (
                <>
                    <Heading level={2}>{t($ => $.ACTIONS_WINDOW)}</Heading>
                    <FormLayout inlineLabel>
                        {status.actions.map(summary => (
                            <FieldLayout key={summary.kind} label={actionText(summary.kind)}>
                                <Text>{summary.error ? readErrorText(t, summary.error) : countsText(summary)}</Text>
                            </FieldLayout>
                        ))}
                    </FormLayout>
                    {failures.length > 0 && (
                        <LocalGrid
                            rows={failures}
                            columns={failureColumns(t)}
                            label={t($ => $.FAILED_ACTIONS)}
                            empty={t($ => $.NO_DATA_TO_DISPLAY)}
                            idOf={row => `${row.kind}/${row.namespace}/${row.name}`}
                        />
                    )}

                    <Heading level={2}>{t($ => $.POLICIES)}</Heading>
                    <SectionError error={status.policies.error} truncated={status.policies.truncated} />
                    {status.policies.items && (
                        <LocalGrid rows={status.policies.items} columns={policyColumns(t)} label={t($ => $.POLICIES)} empty={t($ => $.NO_DATA_TO_DISPLAY)} idOf={row => row.name} />
                    )}

                    {status.restorePoints && <RestorePoints section={status.restorePoints} />}

                    <Heading level={2}>{t($ => $.PROFILES)}</Heading>
                    <SectionError error={status.profiles.error} truncated={status.profiles.truncated} />
                    {status.profiles.items && (
                        <LocalGrid rows={status.profiles.items} columns={profileColumns(t)} label={t($ => $.PROFILES)} empty={t($ => $.NO_DATA_TO_DISPLAY)} idOf={row => row.name} />
                    )}
                </>
            )}

            <Trends clusterId={detail.cluster.id} version={checkedAt ?? undefined} />
        </StackView>
    );
};

export interface ClusterPanelProps {
    clusterId: string;
    name: string;
    onClose: () => void;
    onRefreshed: () => void;
}

export const ClusterPanel: React.FC<ClusterPanelProps> = ({ clusterId, name, onClose, onRefreshed }) => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const [detail, setDetail] = useState<ClusterDetail>();
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState<string>();

    const run = useCallback((load: () => Promise<ClusterDetail>, fallback: string) => {
        setLoading(true);
        setError(undefined);
        load()
            .then(setDetail)
            .catch(reason => setError(errorMessage(reason, fallback)))
            .finally(() => setLoading(false));
    }, []);

    useEffect(() => run(() => api.getDetail(clusterId), t($ => $.LOAD_FAILED)), [api, clusterId, run, t]);

    return (
        <SidePanel
            title={name}
            size={SIDE_PANEL_SIZE.l}
            onRequestClose={onClose}
            loading={loading}
            actions={[
                {
                    text: t($ => $.REFRESH),
                    // Reads the cluster now; nothing changes on the cluster.
                    onClick: () => run(() => api.refresh(clusterId).then(next => (onRefreshed(), next)), t($ => $.REFRESH_FAILED)),
                },
                { text: t($ => $.CLOSE), view: ACTION_VIEW.secondary, onClick: onClose },
            ]}
        >
            {error && <NoteBarSh status={NOTEBAR_STATUS.error} compact>{error}</NoteBarSh>}
            {detail && <Details detail={detail} />}
        </SidePanel>
    );
};
