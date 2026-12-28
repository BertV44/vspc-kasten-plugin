import type { PluginCoreModuleConfig } from '@veeam-vspc/shared/vspc/core-modules';
import { CompanyPrefixes, VeeamVspcProductPrefixes } from '@veeam-vspc/shared/vspc/enums';
import { getPortalHomeUrl } from '@veeam-vspc/shared/vspc/helpers';
import { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';
import { ICON_SIZES, Widgets } from '@veeam/icons';
import i18n from 'i18next';

import { configureI18n } from './i18n';

export const coreModuleConfig: PluginCoreModuleConfig = {
    companyPrefix: CompanyPrefixes.VeeamVspc,
    // A storage key: never change it.
    productPrefix: 'KastenPlugin' as VeeamVspcProductPrefixes,
    // The portal's public REST API. Plugin calls skip it (see api.ts).
    restPrefix: '/api/v3',
    tokenManagerConfig: { companyPrefix: CompanyPrefixes.VeeamVspc },
    getLoginPath: (returnUrl?: string) => getPortalHomeUrl('/config/plugins')(returnUrl),
    configuratorConfig: {
        // Only the provider's administrators and operators. The service enforces the same rule.
        allRolesPaths: {
            [UserRole.PortalAdministrator]: () => import('./roles').then(file => file.roleConfig(UserRole.PortalAdministrator)),
            [UserRole.PortalOperator]: () => import('./roles').then(file => file.roleConfig(UserRole.PortalOperator)),
        },
    },
    langConfig: { i18nPromise: configureI18n(i18n) },
    defaultAppData: {
        portalLogo: <Widgets size={ICON_SIZES.xl} />,
        fixedPortalName: 'Kasten K10',
        defaultPortalName: 'Kasten K10',
    },
    isDevPanelAllowedInDevMode: false,
};
