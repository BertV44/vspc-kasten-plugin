import { CompanyPrefixes } from '@veeam-vspc/shared/vspc/enums';
import { ProductSections } from '@veeam-vspc/shared/vspc/helpers';

export interface RoleLookup {
    answered: boolean;
    role: string | null;
}

export interface Identity {
    role: string;
    source: 'header' | 'token';
    grpc: RoleLookup;
    rest: RoleLookup;
}

export type RequestForm = 'token-header' | 'portal';

export interface MeResult {
    status: number;
    form: RequestForm;
    identity?: Identity;
    code?: string;
}

// The portal key differs between VSPC versions: the first is the SDK value, the second is reported for 9.4.
const TOKEN_KEYS = [
    `${CompanyPrefixes.VeeamVspc}/${ProductSections.General}/${ProductSections.Token}`,
    'veeam-vspc/general/token',
];

const readAccessToken = (): string | undefined => {
    for (const key of TOKEN_KEYS) {
        try {
            const token = JSON.parse(window.localStorage.getItem(key) ?? 'null')?.access_token;
            if (typeof token === 'string' && token) {
                return token;
            }
        } catch {
            // Not the portal token format: try the next key.
        }
    }
    return undefined;
};

// The path as VSPC serves the page, which may differ in case from the build-time plugin ID.
const apiBase = (): string =>
    /^\/plugins\/[^/]+/i.exec(window.location.pathname)?.[0] ?? `/plugins/${process.env.PLUGIN_ID}`;

const send = (form: RequestForm): Promise<Response> => {
    const token = readAccessToken();
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (token) {
        headers['X-Vspc-Access-Token'] = token;
    }
    if (form === 'portal') {
        headers['X-Ui-Request'] = 'true';
        if (token) {
            headers.Authorization = `Bearer ${token}`;
        }
    }
    return fetch(`${apiBase()}/api/v1/me`, { headers, credentials: 'same-origin' });
};

/** VSPC 9.2 and 9.3 are reported to refuse Authorization on plugin routes, 9.4 to require it. */
export const getMe = async (): Promise<MeResult> => {
    let form: RequestForm = 'token-header';
    let response = await send(form);
    if (response.status === 403) {
        form = 'portal';
        response = await send(form);
    }
    const body = await response.json().catch(() => undefined);
    return response.ok
        ? { status: response.status, form, identity: body }
        : { status: response.status, form, code: body?.code };
};
