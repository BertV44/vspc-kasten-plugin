import React from 'react';
import { Outlet } from 'react-router-dom';
import { observer } from 'mobx-react-lite';
import {
    GoBackButton,
    NotificationBarWrapper,
    PortalBodyLayout,
    PortalHeader,
    PortalLayout,
    useGlobalAppData,
    useGlobalContext,
    useGlobalLang,
} from '@veeam-vspc/shared/components';
import { NavigationMenuState } from '@veeam-vspc/shared/generic/enums';
import type { VspcAppRouteItem } from '@veeam-vspc/shared/components';

import type { PluginLang } from '../configs/lang';

export interface PluginLayoutProps {
    currentPath?: string;
    items: VspcAppRouteItem[];
}

export const PluginLayout: React.FC<PluginLayoutProps> = observer(({ currentPath, items }) => {
    const lang = useGlobalLang<PluginLang>();
    const appData = useGlobalAppData();
    const { getLoginPath } = useGlobalContext();

    return (
        <PortalLayout currentPath={currentPath ?? ''}>
            <PortalBodyLayout
                currentPath={currentPath ?? ''}
                items={items}
                header={<PortalHeader />}
                portalSideMenuProps={{
                    renderHeader: () => (
                        <GoBackButton
                            text={lang.GO_BACK}
                            isCompact={appData.navigationMenuState === NavigationMenuState.Collapsed}
                            onClick={(event: React.MouseEvent) => {
                                event.preventDefault();
                                window.location.assign(getLoginPath());
                            }}
                        />
                    ),
                }}
            >
                <NotificationBarWrapper>
                    <Outlet key={currentPath} />
                </NotificationBarWrapper>
            </PortalBodyLayout>
        </PortalLayout>
    );
});
