import React from 'react';
import { Outlet } from 'react-router-dom';
import { observer } from 'mobx-react-lite';
import { GoBackButton } from '@veeam/components';
import { PortalBodyLayout, PortalLayout, useGlobalAppData, useGlobalContext } from '@veeam-vspc/shared/components';
import type { VspcAppRouteItem } from '@veeam-vspc/shared/components';
import { NavigationMenuState } from '@veeam-vspc/shared/vspc/enums';
import { useTranslation } from 'react-i18next';

export interface PluginLayoutProps {
    currentPath?: string;
    items: VspcAppRouteItem[];
}

export const PluginLayout: React.FC<PluginLayoutProps> = observer(({ currentPath = '', items }) => {
    const { t } = useTranslation();
    const appData = useGlobalAppData();
    const { getLoginPath } = useGlobalContext();

    return (
        <PortalLayout currentPath={currentPath}>
            <PortalBodyLayout
                currentPath={currentPath}
                items={items}
                portalSideMenuProps={{
                    renderHeader: () => (
                        <GoBackButton
                            text={t($ => $.GO_BACK)}
                            compact={appData.navigationMenuState === NavigationMenuState.Collapsed}
                            onClick={event => {
                                event.preventDefault();
                                window.location.assign(getLoginPath());
                            }}
                        />
                    ),
                }}
            >
                <Outlet key={currentPath} />
            </PortalBodyLayout>
        </PortalLayout>
    );
});
