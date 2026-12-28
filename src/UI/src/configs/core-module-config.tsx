import React from 'react';
import type { PluginCoreModuleConfig } from '@veeam-vspc/shared/vspc/core-modules';
import { getPortalHomeUrl } from '@veeam-vspc/shared/vspc/helpers';
import { CompanyPrefixes, VeeamVspcProductPrefixes } from '@veeam-vspc/shared/vspc/enums';
import { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';
import { ICON_SIZES, ProductLogoVSPC } from '@veeam-vspc/shared/icons';

import { resolveLocale } from './lang';

export const locale = resolveLocale(navigator.languages);

export const coreModuleConfig: PluginCoreModuleConfig = {
    restPrefix: '/api/v3',
    baseUrl: '/uiapi',
    companyPrefix: CompanyPrefixes.VeeamVspc,
    productPrefix: 'KastenPlugin' as VeeamVspcProductPrefixes,
    getLoginPath: (returnUrl?: string) => getPortalHomeUrl('/config/plugins')(returnUrl),
    configuratorConfig: {
        allRolesPaths: {
            [UserRole.PortalAdministrator]: () =>
                import('./roles').then(file => file.roleConfig(UserRole.PortalAdministrator)),
            [UserRole.PortalOperator]: () =>
                import('./roles').then(file => file.roleConfig(UserRole.PortalOperator)),
        },
    },
    langConfig: {
        defaultLocale: locale,
        allLangPaths: {
            en: () => import('../locales/en.json').then(file => file.default),
            fr: () => import('../locales/fr.json').then(file => file.default),
        },
    },
    fileTransportConfig: { authorizationCodeProps: { queryKey: 'x-authorization-code' } },
    defaultAppData: {
        locale,
        portalLogo: <ProductLogoVSPC size={ICON_SIZES.xl} />,
        fixedPortalName: 'Kasten K10',
        defaultPortalName: 'Kasten K10',
    },
    isDevPanelAllowedInDevMode: false,
};
