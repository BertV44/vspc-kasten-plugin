import { useMemo } from 'react';
import { useGlobalServices } from '@veeam-vspc/shared/components';
import type { TransportRequestOptions, TransportService } from '@veeam-vspc/shared/generic/core';
import type { BaseRequestData } from '@veeam-vspc/shared/generic/interfaces';
import { appMountPath } from '@veeam-vspc/shared/vspc/helpers';

// The browser's view of the service models (src/Service/Kasten/ClusterStatus.cs and ClusterHealth.cs),
// written by hand. The service leaves out null members, so every nullable member is also optional.

export type TokenState = 'Missing' | 'Valid' | 'ExpiringSoon' | 'Expired';
export type HealthState = 'Unknown' | 'Healthy' | 'Warning' | 'Critical';
export type HealthReason =
    | 'TokenRejected'
    | 'TokenExpiringSoon'
    | 'ClusterUnreadable'
    | 'ReadIncomplete'
    | 'ActionsFailed'
    | 'ActionsRetrying'
    | 'PolicyInvalid'
    | 'ProfileInvalid'
    | 'LicenseNotValid'
    | 'ReportMissingOrOld'
    | 'RestorePointsStale';
export type ReadErrorKind =
    | 'TokenRejected'
    | 'Forbidden'
    | 'NotFound'
    | 'CertificateUntrusted'
    | 'RedirectRefused'
    | 'Unreachable'
    | 'Timeout'
    | 'Unexpected';

export interface TokenInfo {
    state: TokenState;
    expiresAt?: string | null;
    fromClaim: boolean;
}

export interface ClusterHealth {
    state: HealthState;
    reasons: HealthReason[];
}

export interface ClusterSummary {
    id: string;
    name: string;
    endpoint: string;
    kastenNamespace: string;
    hasCaCertificate: boolean;
    caCertificatePem?: string | null;
    token: TokenInfo;
    /** The VSPC company the cluster is linked to, if any. */
    companyUid?: string | null;
    /** Absent when VSPC did not answer or does not know the company. */
    companyName?: string | null;
    /** True when VSPC answered with its whole company list and the linked company is not in it. */
    companyUnknown?: boolean;
}

/** The company of a cluster, as the summary and the overview carry it. */
export interface ClusterCompany {
    companyUid?: string | null;
    companyName?: string | null;
    companyUnknown?: boolean;
}

export interface ClusterOverview extends ClusterCompany {
    id: string;
    name: string;
    endpoint: string;
    token: TokenInfo;
    health: ClusterHealth;
    checkedAt?: string | null;
    k10Version?: string | null;
    policyCount?: number | null;
    pausedPolicyCount?: number | null;
    failedActions?: number | null;
    completedActions?: number | null;
    /** Nodes counted by the license and allowed by it, from the latest Kasten report. Null without a report and on a row from the history. */
    nodeCount?: number | null;
    nodeLimit?: number | null;
    /** True when the row is the last recorded read, because the service has not read the cluster since it started. */
    fromHistory: boolean;
}

export interface ReadError {
    kind: ReadErrorKind;
    httpStatus?: number | null;
}

export interface Section<T> {
    items?: T[] | null;
    truncated: boolean;
    error?: ReadError | null;
}

export interface ActionRun {
    state?: string | null;
    startTime?: string | null;
    endTime?: string | null;
    error?: string | null;
}

export interface PolicyStatus {
    name: string;
    frequency?: string | null;
    paused: boolean;
    actions: string[];
    validation?: string | null;
    lastRun?: ActionRun | null;
}

export interface ProfileStatus {
    name: string;
    type?: string | null;
    validation?: string | null;
}

export interface ReportSummary {
    name: string;
    reportTime?: string | null;
    k10Version?: string | null;
    clusterName?: string | null;
    licensing?: { status?: string | null; type?: string | null; nodeCount?: number | null; nodeLimit?: number | null; expiry?: string | null } | null;
    compliance?: { applicationCount?: number | null; compliantCount?: number | null; nonCompliantCount?: number | null; unmanagedCount?: number | null } | null;
}

export interface ActionFailure {
    name: string;
    namespace?: string | null;
    policy?: string | null;
    appNamespace?: string | null;
    startTime?: string | null;
    error?: string | null;
}

export interface ActionSummary {
    kind: 'run' | 'backup' | 'export';
    since: string;
    byState?: Record<string, number> | null;
    failures?: ActionFailure[] | null;
    truncated: boolean;
    error?: ReadError | null;
}

/** The restore points of one application namespace (src/Service/Kasten/ClusterStatus.cs). */
export interface RestorePointNamespace {
    namespace: string;
    newest?: string | null;
    count: number;
    policies: string[];
    stale: boolean;
}

/** Only namespaces with at least one restore point. `capped`: more namespaces than `items`; `truncated`: the list read was cut. */
export interface RestorePointSection {
    items?: RestorePointNamespace[] | null;
    truncated: boolean;
    capped: boolean;
    namespaceCount: number;
    staleCount: number;
    error?: ReadError | null;
}

export interface ClusterStatus {
    id: string;
    name: string;
    checkedAt: string;
    token: TokenInfo;
    report: { latest?: ReportSummary | null; truncated: boolean; error?: ReadError | null };
    policies: Section<PolicyStatus>;
    profiles: Section<ProfileStatus>;
    actions: ActionSummary[];
    /** Absent when the service did not read restore points. */
    restorePoints?: RestorePointSection | null;
}

export interface ClusterDetail {
    cluster: ClusterSummary;
    health: ClusterHealth;
    status?: ClusterStatus | null;
    /** True when the service has not read the cluster since it started: the health is that of the last recorded read, and there is no status. */
    fromHistory?: boolean;
    /** When the recorded read was made. Only with fromHistory; a live read carries it in status. */
    checkedAt?: string | null;
    /** The Kasten version of the recorded read. Only with fromHistory. */
    k10Version?: string | null;
}

export interface HistoryDay {
    /** The UTC day, yyyy-MM-dd. */
    date: string;
    reads: number;
    /** The worst health of the day's reads; absent on a day with no read. */
    worst?: HealthState | null;
    /** The highest failed count (24 h window) among the day's reads. */
    failed?: number | null;
    /** The highest completed count (24 h window) among the day's reads. */
    completed?: number | null;
}

/** The daily trend of a cluster (src/Service/Kasten/ReadHistoryStore.cs). */
export interface ClusterHistory {
    clusterId: string;
    days: number;
    from: string;
    to: string;
    reads: number;
    series: HistoryDay[];
    /** Completed over completed plus failed, from 0 to 1; absent when nothing was counted. */
    successRate?: number | null;
}

/** The body of a cluster add or change. A token left out keeps the saved one (change only). */
export interface ClusterInput {
    name: string;
    endpoint: string;
    kastenNamespace: string;
    token?: string;
    caCertificatePem: string;
    /** The VSPC company to link the cluster to; null for none. */
    companyUid: string | null;
}

/** A VSPC company, uid and name only (src/Service/Controllers/CompaniesController.cs). */
export interface CompanyOption {
    uid: string;
    name: string;
}

/** At most 500 companies, by name. `truncated`: VSPC has more than `items` holds. */
export interface CompanyList {
    items: CompanyOption[];
    truncated: boolean;
}

/** The body of a connection test: the dialog fields, and the saved cluster being edited. */
export interface ClusterTestInput extends Omit<ClusterInput, 'companyUid'> {
    /** The saved cluster being edited. With no token, its saved token is used while the address and the CA stay the same. */
    id?: string;
}

/** `message` is in the portal language of the service. A failed test is an answer, not an error. */
export interface ClusterTestResult {
    succeeded: boolean;
    message: string;
    error?: ReadError | null;
}

/** The plugin settings (src/Service/Controllers/SettingsController.cs). */
export interface PluginSettings {
    summaryEmailEnabled: boolean;
    summaryEmailOnlyWithProblems: boolean;
    perPolicyAlarmsEnabled: boolean;
    billingEnabled: boolean;
    /** The optional features this version of the service offers. A setting is shown only while its feature is true. */
    features: { perPolicyAlarms: boolean; billing: boolean };
}

/** A setting left out keeps its value. */
export type PluginSettingsInput = Partial<Omit<PluginSettings, 'features'>>;

// The plugin's own API goes through the portal transport, which owns the token. A plugin call adds the
// plugin mount itself and turns the portal prefixes off. The pages show failures themselves, so the
// portal error dialog stays off unless a caller has no place of its own for the message.
const options = (showDefaultError: boolean): Partial<TransportRequestOptions> => ({
    skipBaseUrl: true,
    skipRestPrefix: true,
    notShowDefaultError: !showDefaultError,
});

const at = (path: string) => `${appMountPath}/api/v1/kasten${path}`;
const cluster = (id: string) => `/clusters/${encodeURIComponent(id)}`;

export class KastenApi {
    constructor(private readonly transport: TransportService<unknown>) {}

    getOverview(showDefaultError = false): Promise<ClusterOverview[]> {
        return this.transport.get<unknown, ClusterOverview[]>(at('/overview'), undefined, options(showDefaultError));
    }

    getDetail(id: string): Promise<ClusterDetail> {
        return this.transport.get<unknown, ClusterDetail>(at(`${cluster(id)}/status`), undefined, options(false));
    }

    refresh(id: string): Promise<ClusterDetail> {
        return this.transport.post<object, ClusterDetail>(at(`${cluster(id)}/refresh`), {} as object & BaseRequestData, options(false));
    }

    /** The daily trend over the last 7 or 30 UTC days. Reads no cluster. */
    getHistory(id: string, days: 7 | 30): Promise<ClusterHistory> {
        return this.transport.get<unknown, ClusterHistory>(at(`${cluster(id)}/history?days=${days}`), undefined, options(false));
    }

    getClusters(): Promise<ClusterSummary[]> {
        return this.transport.get<unknown, ClusterSummary[]>(at('/clusters'), undefined, options(false));
    }

    create(input: ClusterInput): Promise<ClusterSummary> {
        return this.transport.post<ClusterInput, ClusterSummary>(at('/clusters'), input as ClusterInput & BaseRequestData, options(false));
    }

    update(id: string, input: ClusterInput): Promise<ClusterSummary> {
        return this.transport.put<ClusterInput, ClusterSummary>(at(cluster(id)), input as ClusterInput & BaseRequestData, options(false));
    }

    /** The VSPC companies a cluster can be linked to, read by the service. Portal Administrator only. */
    getCompanies(): Promise<CompanyList> {
        return this.transport.get<unknown, CompanyList>(at('/companies'), undefined, options(false));
    }

    /** Reads the policies of the cluster of the dialog now. Saves nothing. */
    testCluster(input: ClusterTestInput): Promise<ClusterTestResult> {
        return this.transport.post<ClusterTestInput, ClusterTestResult>(at('/clusters/test'), input as ClusterTestInput & BaseRequestData, options(false));
    }

    getSettings(): Promise<PluginSettings> {
        return this.transport.get<unknown, PluginSettings>(at('/settings'), undefined, options(false));
    }

    saveSettings(input: PluginSettingsInput): Promise<PluginSettings> {
        return this.transport.put<PluginSettingsInput, PluginSettings>(at('/settings'), input as PluginSettingsInput & BaseRequestData, options(false));
    }

    remove(id: string): Promise<unknown> {
        return this.transport.delete<unknown, unknown>(at(cluster(id)), undefined, options(false));
    }
}

export const useKastenApi = (): KastenApi => {
    const { transportService } = useGlobalServices();
    return useMemo(() => new KastenApi(transportService), [transportService]);
};

export { errorMessage } from './errors';
