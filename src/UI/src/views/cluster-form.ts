// The checks of the cluster form, kept free of React so that they run in plain tests. They mirror the
// service (ClustersController.Apply), which checks every body again.

/** https://host or https://host:port, with no path, user, query or fragment. */
export const endpointPattern = /^https:\/\/[^/\s@?#:]+(:\d{1,5})?\/?$/i;

/** A Kubernetes namespace name (DNS label), 63 characters at most. */
export const namespacePattern = /^[a-z0-9]([-a-z0-9]*[a-z0-9])?$/;

export const looksLikePem = (text: string): boolean => text.includes('-----BEGIN CERTIFICATE-----');

/**
 * Whether a change moves the token to another server or trust: the service then refuses to keep the
 * saved token, so the form asks for it. The service stores the address without a trailing slash.
 */
export const tokenScopeChanged = (
    saved: { endpoint: string; caCertificatePem?: string | null },
    form: { endpoint: string; caCertificatePem: string },
): boolean =>
    form.endpoint.trim().replace(/\/$/, '').toLowerCase() !== saved.endpoint.toLowerCase()
    || form.caCertificatePem.trim() !== (saved.caCertificatePem ?? '').trim();

/** One row of the company list. An empty uid stands for no company. */
export interface CompanyChoice {
    uid: string;
    name: string;
}

/**
 * The choices of the company list: "no company" first, then the companies VSPC returned. The company the cluster is
 * already linked to is always present, even when the service did not return it (VSPC did not answer, the list was cut,
 * or the company is gone), so that saving the dialog does not unlink the cluster by accident.
 */
export const companyChoices = (
    companies: { uid: string; name: string }[],
    current: { uid?: string | null; name?: string | null } | undefined,
    noCompany: string,
    unknown: (uid: string) => string,
): CompanyChoice[] => {
    const choices: CompanyChoice[] = [{ uid: '', name: noCompany }];
    if (current?.uid && !companies.some(company => company.uid === current.uid)) {
        choices.push({ uid: current.uid, name: current.name ?? unknown(current.uid) });
    }
    return [...choices, ...companies];
};

/** The company of a cluster as a line of text: its name, else the uid marked unknown or alone, else nothing. */
export const companyLabel = (
    cluster: { companyUid?: string | null; companyName?: string | null; companyUnknown?: boolean },
    unknown: (uid: string) => string,
): string => {
    if (!cluster.companyUid) {
        return '';
    }
    if (cluster.companyName) {
        return cluster.companyName;
    }
    return cluster.companyUnknown ? unknown(cluster.companyUid) : cluster.companyUid;
};
