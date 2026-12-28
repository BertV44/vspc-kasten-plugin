import { List, ListFilled } from '@veeam/icons';
import type { UserConfigData } from '@veeam-vspc/shared/vspc/core';
import type { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';
import { RouteLevels } from '@veeam-vspc/shared/vspc/stores';

import { ClustersPage } from '../views/ClustersPage';
import { PluginLayout } from '../views/PluginLayout';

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
            ],
        },
    ],
    sections: [],
});
