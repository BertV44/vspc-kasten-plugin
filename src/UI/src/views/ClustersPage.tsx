import React, { useEffect, useState } from 'react';
import { useGlobalServices } from '@veeam-vspc/shared/components';
import { useTranslation } from 'react-i18next';

import { getSession } from '../api';
import type { SessionInfo } from '../api';

export const ClustersPage: React.FC = () => {
    const { t } = useTranslation();
    const { transportService } = useGlobalServices();
    const [session, setSession] = useState<SessionInfo>();
    const [failed, setFailed] = useState(false);

    useEffect(() => {
        getSession(transportService).then(setSession).catch(() => setFailed(true));
    }, [transportService]);

    const roleName = (role: string | null): string => {
        switch (role) {
            case 'Administrator':
                return t($ => $.ROLE_ADMINISTRATOR);
            case 'Operator':
                return t($ => $.ROLE_OPERATOR);
            default:
                return role ?? '-';
        }
    };

    let message: string | undefined;
    if (failed) {
        message = t($ => $.REQUEST_FAILED);
    } else if (!session) {
        message = t($ => $.CHECKING_ACCESS);
    }

    const rows: [string, string][] = session
        ? [
            [t($ => $.USER_NAME), session.userName ?? '-'],
            [t($ => $.GRPC_LOOKUP), roleName(session.role)],
            [t($ => $.REST_LOOKUP), session.rest.answered ? roleName(session.rest.role) : t($ => $.NO_ANSWER)],
        ]
        : [];

    return (
        <div style={{ padding: 24 }}>
            <h1>Kasten K10</h1>
            <p>{t($ => $.COMMUNITY_NOTICE)}</p>
            {message && <p role="status">{message}</p>}
            {session && (
                <>
                    <p>{t($ => $.YOUR_ROLE)}: <strong>{roleName(session.role)}</strong></p>
                    <h2>{t($ => $.DIAGNOSTICS)}</h2>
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
