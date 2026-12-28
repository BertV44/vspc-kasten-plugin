import '@veeam-vspc/shared/styles';
import React from 'react';
import { createRoot } from 'react-dom/client';
import { AppRoot, VspcAppContainer } from '@veeam-vspc/shared/components';
import type { AppRootProps } from '@veeam-vspc/shared/components';
import { PluginCoreModule } from '@veeam-vspc/shared/vspc/core-modules';

import { coreModuleConfig, locale } from './configs/core-module-config';

document.documentElement.lang = locale;

const props: AppRootProps<PluginCoreModule> = { coreModule: new PluginCoreModule(coreModuleConfig) };

createRoot(document.getElementById('root')!).render(
    <AppRoot {...props}>
        <VspcAppContainer />
    </AppRoot>,
);
