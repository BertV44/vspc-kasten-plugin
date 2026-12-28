import React from 'react';
import { Icon } from '@veeam-vspc/shared/components';
import { RouteLevels } from '@veeam-vspc/shared/vspc/stores';
import { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';
import type { UserConfigData } from '@veeam-vspc/shared/vspc/core';

import { ClustersPage } from '../views/ClustersPage';
import { PluginLayout } from '../views/PluginLayout';
import iconSrc from '../../public/favicon.png';

/** Only portal administrators and operators get routes. The service enforces the same rule. */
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
                    navIcon: () => <Icon src={iconSrc} />,
                    level: RouteLevels.NavMenuItem,
                    navNameKey: 'CLUSTERS',
                },
            ],
        },
    ],
    sections: [],
});
