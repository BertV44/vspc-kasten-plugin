import React from 'react';
import { STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, Text } from '@veeam/components';
import { useGlobalAppData } from '@veeam-vspc/shared/components';
import { getStatusIcon, renderShortDateAndTimeForColumn, StatusTypes } from '@veeam-vspc/shared/vspc/helpers';
import { observer } from 'mobx-react-lite';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';

import type { HealthReason, HealthState, ReadError, TokenInfo, TokenState } from '../api';

// Records over the API unions: a member the service adds fails the type check here.
const healthStatuses: Record<HealthState, StatusTypes> = {
    Unknown: StatusTypes.NotSet,
    Healthy: StatusTypes.Success,
    Warning: StatusTypes.Warning,
    Critical: StatusTypes.Error,
};

const tokenStatuses: Record<TokenState, StatusTypes> = {
    Missing: StatusTypes.Error,
    Valid: StatusTypes.Success,
    ExpiringSoon: StatusTypes.Warning,
    Expired: StatusTypes.Error,
};

export const healthText = (t: TFunction, state: HealthState): string => ({
    Unknown: t($ => $.HEALTH_UNKNOWN),
    Healthy: t($ => $.HEALTH_HEALTHY),
    Warning: t($ => $.HEALTH_WARNING),
    Critical: t($ => $.HEALTH_CRITICAL),
} satisfies Record<HealthState, string>)[state];

export const reasonText = (t: TFunction, reason: HealthReason): string => ({
    TokenRejected: t($ => $.REASON_TOKEN_REJECTED),
    TokenExpiringSoon: t($ => $.REASON_TOKEN_EXPIRING_SOON),
    ClusterUnreadable: t($ => $.REASON_CLUSTER_UNREADABLE),
    ReadIncomplete: t($ => $.REASON_READ_INCOMPLETE),
    ActionsFailed: t($ => $.REASON_ACTIONS_FAILED),
    ActionsRetrying: t($ => $.REASON_ACTIONS_RETRYING),
    PolicyInvalid: t($ => $.REASON_POLICY_INVALID),
    ProfileInvalid: t($ => $.REASON_PROFILE_INVALID),
    LicenseNotValid: t($ => $.REASON_LICENSE_NOT_VALID),
    ReportMissingOrOld: t($ => $.REASON_REPORT_MISSING_OR_OLD),
    RestorePointsStale: t($ => $.REASON_RESTORE_POINTS_STALE),
} satisfies Record<HealthReason, string>)[reason];

export const tokenText = (t: TFunction, state: TokenState): string => ({
    Missing: t($ => $.TOKEN_MISSING),
    Valid: t($ => $.TOKEN_VALID),
    ExpiringSoon: t($ => $.TOKEN_EXPIRING_SOON),
    Expired: t($ => $.TOKEN_EXPIRED),
} satisfies Record<TokenState, string>)[state];

export const readErrorText = (t: TFunction, error: ReadError): string => {
    const text = ({
        TokenRejected: t($ => $.READ_ERROR_TOKEN_REJECTED),
        Forbidden: t($ => $.READ_ERROR_FORBIDDEN),
        NotFound: t($ => $.READ_ERROR_NOT_FOUND),
        CertificateUntrusted: t($ => $.READ_ERROR_CERTIFICATE_UNTRUSTED),
        RedirectRefused: t($ => $.READ_ERROR_REDIRECT_REFUSED),
        Unreachable: t($ => $.READ_ERROR_UNREACHABLE),
        Timeout: t($ => $.READ_ERROR_TIMEOUT),
        Unexpected: t($ => $.READ_ERROR_UNEXPECTED),
    } satisfies Record<ReadError['kind'], string>)[error.kind];
    return error.httpStatus ? `${text} (HTTP ${error.httpStatus})` : text;
};

/** A Kasten state as the cluster names it (Complete, Failed, Success, ...), with the icon VSPC gives it. */
export const StatusLine: React.FC<{ status: StatusTypes | string | null | undefined; text: string }> = ({ status, text }) => (
    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
        {status ? getStatusIcon(status) : null}
        <Text>{text}</Text>
    </StackView>
);

export const HealthLine: React.FC<{ state: HealthState }> = ({ state }) => {
    const { t } = useTranslation();
    return <StatusLine status={healthStatuses[state]} text={healthText(t, state)} />;
};

/** The token state and, when known, its expiry date. */
export const TokenLine: React.FC<{ token: TokenInfo }> = observer(({ token }) => {
    const { t } = useTranslation();
    const { formats } = useGlobalAppData();
    const date = token.expiresAt ? renderShortDateAndTimeForColumn(token.expiresAt, formats.netShortDate, formats.netShortTime) : null;
    const text = date ? `${tokenText(t, token.state)}, ${t($ => $.EXPIRES_ON, { date })}` : tokenText(t, token.state);
    return <StatusLine status={tokenStatuses[token.state]} text={text} />;
});

/** A date and time in the user's portal format; a dash when there is none. */
export const DateText: React.FC<{ value: string | null | undefined }> = observer(({ value }) => {
    const { formats } = useGlobalAppData();
    return <Text>{renderShortDateAndTimeForColumn(value ?? '', formats.netShortDate, formats.netShortTime)}</Text>;
});
