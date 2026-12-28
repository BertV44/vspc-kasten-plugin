import '@veeam-vspc/shared/styles';
import { configureUnsupportedBrowser } from '@veeam/unsupported-browser';
import { AppRoot, startApp, VspcAppContainer } from '@veeam-vspc/shared/components';
import type { AppRootProps } from '@veeam-vspc/shared/components';
import { ExternalPluginCoreModule } from '@veeam-vspc/shared/vspc/core-modules';
import { createRoot } from 'react-dom/client';

import { coreModuleConfig } from './configs/core-module-config';

configureUnsupportedBrowser({});

const props: AppRootProps<ExternalPluginCoreModule> = { coreModule: new ExternalPluginCoreModule(coreModuleConfig) };

// The portal owns the session and the token: the plugin never reads or writes them itself.
startApp(
    { companyPrefix: coreModuleConfig.companyPrefix, tokenManagerService: props.coreModule.tokenManagerService },
    () => createRoot(document.getElementById('root')!).render(
        <AppRoot {...props}>
            <VspcAppContainer />
        </AppRoot>,
    ),
);
