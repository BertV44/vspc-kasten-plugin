import type { TransportRequestOptions, TransportService } from '@veeam-vspc/shared/generic/core';
import { appMountPath } from '@veeam-vspc/shared/vspc/helpers';

export interface RestRoleLookup {
    answered: boolean;
    role: string | null;
}

export interface SessionInfo {
    /** VspcUserRole name resolved by the plugin SDK over gRPC. */
    role: string;
    userName: string | null;
    rest: RestRoleLookup;
}

// The plugin's own API goes through the portal transport, which adds Authorization and X-Ui-Request.
// The page shows failures itself, so the portal error dialog is turned off.
const pluginRequest: Partial<TransportRequestOptions> = {
    skipBaseUrl: true,
    skipRestPrefix: true,
    notShowDefaultError: true,
};

export const getSession = (transport: TransportService<unknown>): Promise<SessionInfo> =>
    transport.get<unknown, SessionInfo>(`${appMountPath}/api/v1/kasten/session`, undefined, pluginRequest);
