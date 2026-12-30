import React, { useRef, useState } from 'react';
import { MODAL_VIEW, NOTEBAR_STATUS, SPACE_FILL, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, Text, TOOLBAR_ITEM_TYPE, useModal } from '@veeam/components';
import { Add, ArrowRefresh, Delete, Edit, InfoCircle } from '@veeam/icons';
import { Grid, GridColumnJustify, GridSortDirections, NoteBarSh, SortingMode, ToolbarSh, useGlobalAppData, useGlobalServices, useGridApi } from '@veeam-vspc/shared/components';
import type { GridColumnProps, GridStore } from '@veeam-vspc/shared/components';
import { Limits, NotificationDialogsTextKeys } from '@veeam-vspc/shared/vspc/core';
import { observer } from 'mobx-react-lite';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';

import { errorMessage, useKastenApi } from '../api';
import type { ClusterOverview } from '../api';
import { ClusterDialog } from './ClusterDialog';
import { ClusterPanel } from './ClusterPanel';
import { companyLabel } from './cluster-form';
import { NodeTotalsLine } from './NodeTotals';
import { DateText, HealthLine, reasonText, TokenLine } from './status';

// The overview holds every cluster (at most 50, MaxClusters in the service): the grid sorts in the browser.
export const columns = (t: TFunction): GridColumnProps<ClusterOverview>[] => [
    {
        id: 'health',
        title: t($ => $.COLUMN_HEALTH),
        cell: row => <HealthLine state={row.health.state} />,
        sorterFn: (a, b) => severity(a) - severity(b),
        width: 140,
    },
    { id: 'name', title: t($ => $.COLUMN_NAME), cell: row => row.name, minWidth: 160 },
    {
        id: 'reasons',
        title: t($ => $.COLUMN_REASONS),
        cell: row => (row.token.state === 'Missing' && row.health.reasons.length === 0
            ? t($ => $.TOKEN_MISSING_REASON)
            : row.health.reasons.map(reason => reasonText(t, reason)).join('; ')),
        minWidth: 240,
        isSortable: false,
    },
    { id: 'k10Version', title: t($ => $.COLUMN_K10_VERSION), cell: row => row.k10Version, width: 120 },
    {
        id: 'policyCount',
        title: t($ => $.COLUMN_POLICIES),
        cell: row => (row.policyCount == null ? null : t($ => $.POLICIES_WITH_PAUSED, { total: row.policyCount, paused: row.pausedPolicyCount ?? 0 })),
        sorterFn: (a, b) => (a.policyCount ?? -1) - (b.policyCount ?? -1),
        width: 140,
    },
    {
        id: 'nodeCount',
        title: t($ => $.COLUMN_NODES),
        cell: row => (row.nodeCount == null ? null : t($ => $.NODES_OF_LIMIT, { used: row.nodeCount, limit: row.nodeLimit ?? '-' })),
        sorterFn: (a, b) => (a.nodeCount ?? -1) - (b.nodeCount ?? -1),
        justify: GridColumnJustify.Right,
        width: 120,
    },
    {
        id: 'failedActions',
        title: t($ => $.COLUMN_FAILED_ACTIONS),
        cell: row => row.failedActions,
        sorterFn: (a, b) => (a.failedActions ?? -1) - (b.failedActions ?? -1),
        justify: GridColumnJustify.Right,
        width: 130,
    },
    {
        id: 'completedActions',
        title: t($ => $.COLUMN_COMPLETED_ACTIONS),
        cell: row => row.completedActions,
        sorterFn: (a, b) => (a.completedActions ?? -1) - (b.completedActions ?? -1),
        justify: GridColumnJustify.Right,
        width: 130,
    },
    {
        id: 'token',
        title: t($ => $.COLUMN_TOKEN),
        cell: row => <TokenLine token={row.token} />,
        sorterFn: (a, b) => (a.token.expiresAt ?? '').localeCompare(b.token.expiresAt ?? ''),
        minWidth: 220,
    },
    {
        id: 'checkedAt',
        title: t($ => $.COLUMN_CHECKED_AT),
        cell: row => (row.fromHistory
            ? <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}><DateText value={row.checkedAt} /><Text>{t($ => $.FROM_HISTORY)}</Text></StackView>
            : <DateText value={row.checkedAt} />),
        sorterFn: (a, b) => (a.checkedAt ?? '').localeCompare(b.checkedAt ?? ''),
        width: 260,
    },
    { id: 'endpoint', title: t($ => $.COLUMN_ENDPOINT), cell: row => row.endpoint, minWidth: 220, hidden: true },
    {
        id: 'company',
        title: t($ => $.COLUMN_COMPANY),
        cell: row => companyLabel(row, uid => t($ => $.COMPANY_UNKNOWN, { uid })),
        sorterFn: (a, b) => (a.companyName ?? a.companyUid ?? '').localeCompare(b.companyName ?? b.companyUid ?? ''),
        minWidth: 180,
        hidden: true,
    },
];

const severityOrder = { Unknown: 0, Healthy: 1, Warning: 2, Critical: 3 } as const;
const severity = (row: ClusterOverview) => severityOrder[row.health.state];

interface ToolbarProps {
    onAdd: () => void;
    onEdit: (row: ClusterOverview) => void;
    onDetails: (row: ClusterOverview) => void;
}

// An observer: the buttons follow the selection and the user's role.
const ClusterToolbar: React.FC<ToolbarProps> = observer(({ onAdd, onEdit, onDetails }) => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const { notificationService } = useGlobalServices();
    const { portalUser } = useGlobalAppData();
    const gridApi = useGridApi<ClusterOverview, unknown, unknown>();
    const selected = gridApi?.selected ?? [];
    const one = selected.length === 1 ? selected[0] : undefined;
    // The service refuses changes to a Portal Operator (403); the buttons are not shown to it.
    const canChange = portalUser?.isPortalAdministrator() ?? false;

    const refresh = async (row: ClusterOverview) => {
        try {
            await api.refresh(row.id);
        } catch (reason) {
            notificationService.warning(t($ => $.REFRESH), errorMessage(reason, t($ => $.REFRESH_FAILED)));
        }
        gridApi?.reloadGrid(true);
    };

    const remove = async (row: ClusterOverview) => {
        const answer = await notificationService.confirm(t($ => $.REMOVE_CLUSTER), t($ => $.REMOVE_CLUSTER_CONFIRM, { name: row.name }));
        if (answer !== NotificationDialogsTextKeys.Yes) {
            return;
        }
        try {
            await api.remove(row.id);
        } catch (reason) {
            notificationService.warning(t($ => $.REMOVE_CLUSTER), errorMessage(reason, t($ => $.REMOVE_FAILED)));
        }
        gridApi?.reloadGrid();
    };

    return (
        <ToolbarSh
            isLastToolbar
            isAdaptiveLayoutEnabled
            items={[
                ...(canChange
                    ? [
                        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Add />, text: t($ => $.ADD), onClick: () => onAdd() },
                        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Edit />, text: t($ => $.EDIT), disabled: !one, onClick: () => one && onEdit(one) },
                        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Delete />, text: t($ => $.REMOVE), disabled: !one, onClick: () => one && void remove(one) },
                        { type: TOOLBAR_ITEM_TYPE.separator },
                    ] as const
                    : []),
                { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <InfoCircle />, text: t($ => $.DETAILS), disabled: !one, onClick: () => one && onDetails(one) },
                { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <ArrowRefresh />, text: t($ => $.REFRESH), disabled: !one, onClick: () => one && void refresh(one) },
            ]}
        />
    );
});

export const ClustersPage: React.FC = () => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const gridApi = useRef<GridStore<ClusterOverview, unknown, unknown>>(undefined);
    // The rows of the last load, for the node total above the grid.
    const [rows, setRows] = useState<ClusterOverview[]>();
    const reload = () => gridApi.current?.reloadGrid(true);

    const [dialog, dialogActions] = useModal<ClusterOverview>({
        render: ({ data, deactivate }) => <ClusterDialog clusterId={data?.id} onClose={deactivate} onSaved={reload} />,
    });
    const [panel, panelActions] = useModal<ClusterOverview>({
        view: MODAL_VIEW.sidePanel,
        render: ({ data, deactivate }) => (data ? <ClusterPanel clusterId={data.id} name={data.name} onClose={deactivate} onRefreshed={reload} /> : <></>),
    });

    return (
        // The Grid fills the rest of the page and scrolls its rows itself.
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s} spaceFill={SPACE_FILL.all}>
            <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.COMMUNITY_NOTICE)}</NoteBarSh>
            {rows && rows.length > 0 && <NodeTotalsLine rows={rows} />}
            <Grid
                stateId='KastenPlugin.Clusters' // the key of each user's saved columns and sort: never change it
                api={gridApi}
                columns={columns(t)}
                sortingMode={SortingMode.Local}
                disablePagination
                paginationLimit={Limits.MaxInteger32}
                initialState={{ sort: { key: 'health', direction: GridSortDirections.Desc } }}
                selection={{ field: 'id', checkbox: false, multiple: false }}
                accessibility={{ grid: { ariaLabel: t($ => $.CLUSTERS) } }}
                texts={{ empty: t($ => $.NO_CLUSTERS) }}
                onRowDoubleClick={index => {
                    const row = gridApi.current?.pageData[index];
                    if (row) {
                        panelActions.activate(row);
                    }
                }}
                // true: the grid has no place of its own for a failed load, so the portal tells it.
                data={() => api.getOverview(true).then(next => {
                    setRows(next);
                    return { data: next, meta: { pagingInfo: { total: next.length } } };
                })}
                toolbar={
                    <ClusterToolbar
                        onAdd={() => dialogActions.activate()}
                        onEdit={row => dialogActions.activate(row)}
                        onDetails={row => panelActions.activate(row)}
                    />
                }
            />
            {dialog}
            {panel}
        </StackView>
    );
};
