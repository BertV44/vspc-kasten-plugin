import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
    AppLayoutBody,
    CHART_COLOR,
    CHART_SIZE,
    ChartTableLegend,
    DonutChart,
    Link,
    LINK_TARGET,
    NOTEBAR_STATUS,
    PageTitle,
    SPACE_FILL,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_DISTRIBUTION,
    STACK_GAP,
    StackView,
    Text,
    Widget,
    WIDGET_SUMMARY_TILE_DIRECTION,
    WidgetSummaryTiles,
} from '@veeam/components';
import { NoteBarSh } from '@veeam-vspc/shared/components';
import { appMountPath } from '@veeam-vspc/shared/vspc/helpers';
import { useTranslation } from 'react-i18next';
import styled from 'styled-components';

import { useKastenApi } from '../api';
import type { ClusterOverview, HealthState } from '../api';
import { healthText } from './status';
import { SummaryCards } from './SummaryCards';
import { countByHealth, healthStates, nodeTotals } from './summary';

/** The overview reads the cache, never a cluster: a short interval costs little. */
const RefreshInterval = 60_000;

const colors: Record<HealthState, CHART_COLOR> = {
    Healthy: CHART_COLOR.statusSuccess,
    Warning: CHART_COLOR.statusWarning,
    Critical: CHART_COLOR.statusError,
    Unknown: CHART_COLOR.neutral2,
};

// The portal shows the page in a frame as large as its content area, and the body of the plugin's document does
// not scroll (index.html), so a page longer than the frame scrolls itself.
const Frame = styled.div`
    height: 100%;
    overflow-y: auto;
`;

// The two widgets side by side, one under the other on a narrow frame.
const Widgets = styled.div`
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 16px;

    @media (max-width: 900px) {
        grid-template-columns: 1fr;
    }
`;

/**
 * The page that the portal lists in its Home menu, from layout-config/summary-page-config.json, and
 * shows in a frame of /plugins/{guid}/kastenSummary. The portal draws the header and the menu, so the route is a
 * top-level route of each role and this page brings its own title. It counts the clusters per health state from the
 * overview, which reads the last status of every cluster and no cluster itself.
 */
export const KastenSummaryPage: React.FC = () => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const [rows, setRows] = useState<ClusterOverview[]>();
    const [loading, setLoading] = useState(true);
    const [failed, setFailed] = useState(false);

    const load = useCallback(() => {
        api.getOverview()
            .then(next => {
                setRows(next);
                setFailed(false);
            })
            .catch(() => setFailed(true))
            .finally(() => setLoading(false));
    }, [api]);

    useEffect(() => {
        load();
        const timer = setInterval(load, RefreshInterval);
        return () => clearInterval(timer);
    }, [load]);

    const counts = useMemo(() => (rows ? countByHealth(rows) : undefined), [rows]);
    const slices = useMemo(
        () => (counts ? healthStates.map(state => ({ label: healthText(t, state), count: counts[state], color: colors[state] })) : []),
        [counts, t],
    );
    const nodes = useMemo(() => (rows ? nodeTotals(rows) : undefined), [rows]);

    return (
        <Frame>
            <AppLayoutBody pageTitle={<PageTitle title={t($ => $.KASTEN_SUMMARY)} />}>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                    {/* The last answer stays on screen when a refresh fails, and this says that it may be old. */}
                    {failed && rows && <NoteBarSh status={NOTEBAR_STATUS.error} compact>{t($ => $.SUMMARY_REFRESH_FAILED)}</NoteBarSh>}
                    {rows && rows.length > 0 && <SummaryCards rows={rows} />}
                    <Widgets>
                        <Widget
                            title={t($ => $.CLUSTER_HEALTH)}
                            style={{ width: '100%' }}
                            loading={loading}
                            hasError={failed && !rows}
                            errorTitle={t($ => $.LOAD_FAILED)}
                            noData={rows?.length === 0}
                            emptyWidgetTitle={t($ => $.NO_CLUSTERS)}
                        >
                            {/* Always a child: a widget without one shows its empty state, even on an error. */}
                            <StackView gap={STACK_GAP.l} align={STACK_ALIGN.center} distribution={STACK_DISTRIBUTION.center} spaceFill={SPACE_FILL.all}>
                                {counts && (
                                    <>
                                        <DonutChart
                                            size={CHART_SIZE.l}
                                            hasTooltip
                                            totalLabel={`${t($ => $.CLUSTERS)}:`}
                                            data={slices}
                                            accessibility={{ description: t($ => $.CLUSTERS_BY_HEALTH) }}
                                        />
                                        <ChartTableLegend data={slices} texts={{ name: t($ => $.COLUMN_HEALTH), value: t($ => $.CLUSTERS) }} />
                                    </>
                                )}
                            </StackView>
                        </Widget>
                        <Widget
                            title={t($ => $.LICENSE_CONSUMPTION)}
                            style={{ width: '100%' }}
                            loading={loading}
                            hasError={failed && !rows}
                            errorTitle={t($ => $.LOAD_FAILED)}
                            noData={rows?.length === 0}
                            emptyWidgetTitle={t($ => $.NO_CLUSTERS)}
                        >
                            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                                {rows && nodes && (
                                    <>
                                        {/* Two fixed tiles: the tiles of the UI kit do not wrap, and each cluster has its count in the Clusters page. */}
                                        <WidgetSummaryTiles
                                            title={t($ => $.NODES_IN_USE)}
                                            value={nodes.used}
                                            subtitle={t($ => $.NODES_SOURCE)}
                                            // Horizontal: the vertical layout of the UI kit draws neither the value nor the subtitle.
                                            direction={WIDGET_SUMMARY_TILE_DIRECTION.horizontal}
                                            tiles={[
                                                { icon: CHART_COLOR.statusSuccess, label: t($ => $.NODES_CLUSTERS_COUNTED), value: nodes.counted },
                                                { icon: CHART_COLOR.neutral2, label: t($ => $.NODES_CLUSTERS_MISSING), value: nodes.missing },
                                            ]}
                                        />
                                        {nodes.missing > 0 && <Text>{t($ => $.NODES_MISSING, { count: nodes.missing })}</Text>}
                                    </>
                                )}
                            </StackView>
                        </Widget>
                    </Widgets>
                    <Text>{t($ => $.COMMUNITY_NOTICE)}</Text>
                    {/* A full page load of the plugin window, like its card in the Plugin Library. In the frame it must leave the frame. */}
                    <Link href={`${appMountPath}/`} target={LINK_TARGET.top}>{t($ => $.OPEN_CLUSTERS)}</Link>
                </StackView>
            </AppLayoutBody>
        </Frame>
    );
};
