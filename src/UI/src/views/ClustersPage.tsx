import React, { useEffect, useState } from 'react';
import { useGlobalLang } from '@veeam-vspc/shared/components';

import { getMe } from '../api';
import type { MeResult, RoleLookup } from '../api';
import type { PluginLang } from '../configs/lang';

export const ClustersPage: React.FC = () => {
    const lang = useGlobalLang<PluginLang>();
    const [result, setResult] = useState<MeResult>();
    const [failed, setFailed] = useState(false);

    useEffect(() => {
        getMe().then(setResult).catch(() => setFailed(true));
    }, []);

    const text = (key: string): string => (lang as unknown as Record<string, string>)[key] ?? key;
    const lookup = ({ answered, role }: RoleLookup): string => (answered ? role ?? '-' : lang.NO_ANSWER);
    const identity = result?.identity;

    const rows: [string, string][] = result
        ? [
            [lang.HTTP_STATUS, String(result.status)],
            [lang.REQUEST_FORM, result.form === 'portal' ? lang.FORM_PORTAL : lang.FORM_TOKEN_HEADER],
            ...(identity
                ? [
                    [lang.IDENTITY_SOURCE, text(`SOURCE_${identity.source}`)],
                    [lang.GRPC_LOOKUP, lookup(identity.grpc)],
                    [lang.REST_LOOKUP, lookup(identity.rest)],
                ] as [string, string][]
                : []),
        ]
        : [];

    let message: string | undefined;
    if (failed) {
        message = lang.REQUEST_FAILED;
    } else if (!result) {
        message = lang.LOADING;
    } else if (!identity) {
        message = result.code ? text(result.code) : lang.REQUEST_FAILED;
    }

    return (
        <div style={{ padding: 24 }}>
            <h1>Kasten K10</h1>
            <p>{lang.COMMUNITY_NOTICE}</p>
            {message && <p role="status">{message}</p>}
            {identity && <p>{lang.YOUR_ROLE}: <strong>{text(`ROLE_${identity.role}`)}</strong></p>}
            {result && (
                <>
                    <h2>{lang.DIAGNOSTICS}</h2>
                    <table>
                        <tbody>
                            {rows.map(([label, value]) => (
                                <tr key={label}>
                                    <th scope="row" style={{ textAlign: 'left', paddingRight: 24 }}>{label}</th>
                                    <td>{value}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </>
            )}
        </div>
    );
};
