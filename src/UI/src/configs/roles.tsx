import { List, ListFilled, Settings, SettingsFilled } from '@veeam/icons';
import type { UserConfigData } from '@veeam-vspc/shared/vspc/core';
import type { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';
import { RouteLevels } from '@veeam-vspc/shared/vspc/stores';

import { ClustersPage } from '../views/ClustersPage';
import { KastenSummaryPage } from '../views/KastenSummaryPage';
import { PluginLayout } from '../views/PluginLayout';
import { SettingsPage } from '../views/SettingsPage';
import { SUMMARY_PAGE_PATH } from './paths';

export const roleConfig = <T extends UserRole>(role: T): UserConfigData<T, any> => ({
    role,
    routes: [
        {
            path: '',
            index: true,
            component: PluginLayout,
            items: [
                {
                    path: '',
                    exact: true,
                    index: true,
                    component: ClustersPage,
                    navIcon: ({ active }) => (active ? <ListFilled /> : <List />),
                    level: RouteLevels.NavMenuItem,
                    navNameKey: 'CLUSTERS',
                },
                {
                    path: 'settings',
                    exact: true,
                    component: SettingsPage,
                    navIcon: ({ active }) => (active ? <SettingsFilled /> : <Settings />),
                    level: RouteLevels.NavMenuItem,
                    navNameKey: 'SETTINGS',
                },
            ],
        },
        // The page that the portal shows in a frame in its own Home menu (page-config.json). A route beside the
        // layout, because the portal draws the header and the menu around it. No level: the page brings its title.
        {
            path: SUMMARY_PAGE_PATH,
            exact: true,
            component: KastenSummaryPage,
        },
    ],
    sections: [],
});
